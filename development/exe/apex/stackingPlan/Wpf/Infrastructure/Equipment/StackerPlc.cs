using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class StackerPlcSettings
    {
        internal bool Enabled;
        internal string Host;
        internal int Port = 44818;
        internal int Press;
        internal byte[] Route;
        internal void Validate()
        {
            if (!Enabled)
            {
                throw new InvalidDataException("WPF PLC communication is disabled in App.config.");
            }

            if (string.IsNullOrWhiteSpace(Host) || Port < 1 || Port > 65535 || (Press != 1 && Press != 2) || Route == null || Route.Length > 20 || Route.Length % 2 != 0)
            {
                throw new InvalidDataException("Configure Wpf.Plc Host, Port, Press and Route (byte pairs, or direct) before connecting.");
            }
        }
        internal static byte[] ParseRoute(string value)
        {
            if (string.Equals(value, "direct", StringComparison.OrdinalIgnoreCase))
            {
                return new byte[0];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            try
            {
                return value.Split(',').Select(part => byte.Parse(part.Trim(), CultureInfo.InvariantCulture)).ToArray();
            }
            catch (Exception error) when (error is FormatException || error is OverflowException) { throw new InvalidDataException("Wpf.Plc Route must contain decimal byte pairs, or direct."); }
        }
    }
    internal sealed class PlcWords
    {
        internal ushort Type;
        internal int[] Values;
    }
    // Logix symbolic Read/Write Tag services over EtherNet/IP SendRRData.
    // One connection, one request in flight. Never retry a write implicitly.
    internal sealed class LogixPlcConnection : IDisposable
    {
        private readonly TcpClient client = new TcpClient();
        private NetworkStream stream;
        private uint session;
        private ulong context;
        private readonly byte[] route;
        internal LogixPlcConnection(byte[] route)
        {
            this.route = (byte[])route.Clone();
        }
        internal void Connect(string host, int port)
        {
            var opening = client.ConnectAsync(host, port);
            if (!opening.Wait(3000))
            {
                Dispose();
                throw new IOException("PLC connection timed out.");
            }
            opening.GetAwaiter().GetResult();
            stream = client.GetStream();
            stream.ReadTimeout = 3000;
            stream.WriteTimeout = 3000;
            var registered = Exchange(0x65, new byte[] { 1, 0, 0, 0 });
            if (session == 0 || registered.Length != 4 || registered[0] != 1 || registered[1] != 0 || registered[2] != 0 || registered[3] != 0)
            {
                throw new InvalidDataException("Invalid EtherNet/IP registration.");
            }
        }
        private byte[] Exact(int count)
        {
            var data = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(data, offset, count - offset);
                if (read == 0)
                {
                    throw new EndOfStreamException("PLC disconnected.");
                }

                offset += read;
            }
            return data;
        }
        private byte[] Exchange(ushort command, byte[] body)
        {
            ulong expected = ++context;
            using (var packet = new MemoryStream())
            using (var writer = new BinaryWriter(packet))
            {
                writer.Write(command);
                writer.Write((ushort)body.Length);
                writer.Write(session);
                writer.Write(0u);
                writer.Write(expected);
                writer.Write(0u);
                writer.Write(body);
                byte[] bytes = packet.ToArray();
                stream.Write(bytes, 0, bytes.Length);
            }
            byte[] header = Exact(24);
            ushort length = BitConverter.ToUInt16(header, 2);
            uint returnedSession = BitConverter.ToUInt32(header, 4);
            if (BitConverter.ToUInt16(header, 0) != command || BitConverter.ToUInt32(header, 8) != 0 || BitConverter.ToUInt64(header, 12) != expected
                || BitConverter.ToUInt32(header, 20) != 0 || length > 4096 || (command != 0x65 && returnedSession != session))
            {
                throw new InvalidDataException("Invalid or mismatched EtherNet/IP acknowledgement.");
            }

            if (command == 0x65)
            {
                session = returnedSession;
            }

            return Exact(length);
        }
        private static byte[] Reply(byte[] data, byte service)
        {
            if (data.Length < 4 || data[0] != (service | 0x80) || data[1] != 0 || data.Length < 4 + data[3] * 2)
            {
                throw new InvalidDataException("Malformed CIP acknowledgement.");
            }

            if (data[2] != 0)
            {
                throw new InvalidDataException("PLC rejected service 0x" + service.ToString("X2") + " (CIP status 0x" + data[2].ToString("X2") + ").");
            }

            return data.Skip(4 + data[3] * 2).ToArray();
        }
        internal byte[] Service(byte service, byte[] path, byte[] data)
        {
            byte[] request = new[] { service, checked((byte)(path.Length / 2)) }.Concat(path).Concat(data).ToArray();
            if (route.Length != 0)
            {
                using (var packet = new MemoryStream())
                using (var writer = new BinaryWriter(packet))
                {
                    writer.Write(new byte[] { 0x52, 2, 0x20, 6, 0x24, 1, 0x0a, 0x0e });
                    writer.Write((ushort)request.Length);
                    writer.Write(request);
                    if (request.Length % 2 != 0)
                    {
                        writer.Write((byte)0);
                    }

                    writer.Write((byte)(route.Length / 2));
                    writer.Write((byte)0);
                    writer.Write(route);
                    request = packet.ToArray();
                }
            }

            byte[] response;
            using (var packet = new MemoryStream())
            using (var writer = new BinaryWriter(packet))
            {
                writer.Write(0u);
                writer.Write((ushort)0);
                writer.Write((ushort)2);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0xb2);
                writer.Write((ushort)request.Length);
                writer.Write(request);
                response = Exchange(0x6f, packet.ToArray());
            }
            byte[] cip = null;
            using (var reader = new BinaryReader(new MemoryStream(response)))
            {
                if (response.Length < 8 || reader.ReadUInt32() != 0)
                {
                    throw new InvalidDataException("Invalid PLC packet.");
                }

                reader.ReadUInt16();
                int count = reader.ReadUInt16();
                if (count != 2)
                {
                    throw new InvalidDataException("Invalid PLC item count.");
                }

                for (int i = 0; i < count; i++)
                {
                    ushort type = reader.ReadUInt16();
                    int size = reader.ReadUInt16();
                    byte[] item = reader.ReadBytes(size);
                    if (item.Length != size)
                    {
                        throw new InvalidDataException("Truncated PLC packet.");
                    }

                    if (type == 0xb2)
                    {
                        if (cip != null)
                        {
                            throw new InvalidDataException("Duplicate PLC data item.");
                        }

                        cip = item;
                    }
                    else if (type != 0 || size != 0)
                    {
                        throw new InvalidDataException("Unsupported PLC address item.");
                    }
                }
                if (reader.BaseStream.Position != response.Length || cip == null)
                {
                    throw new InvalidDataException("Invalid PLC data items.");
                }
            }
            // Routed success can return the embedded reply directly. Some bridges
            // wrap it in the Unconnected Send response; validate both layers.
            if (route.Length != 0 && cip.Length > 0 && cip[0] == 0xd2)
            {
                cip = Reply(cip, 0x52);
            }

            return Reply(cip, service);
        }
        private static byte[] Path(string tag, int index)
        {
            if ((tag != "XIN" && tag != "XOUT") || index < 0 || index > 39)
            {
                throw new InvalidDataException("Unsupported stacker address.");
            }

            byte[] name = Encoding.ASCII.GetBytes(tag);
            return new byte[] { 0x91, (byte)name.Length }.Concat(name).Concat(name.Length % 2 == 0 ? new byte[0] : new byte[] { 0 }).Concat(new byte[] { 0x28, (byte)index }).ToArray();
        }
        internal PlcWords Read(string tag, int start, int count)
        {
            if (count <= 0 || start + count > 40)
            {
                throw new InvalidDataException("PLC read exceeds the mapped table.");
            }

            byte[] data = Service(0x4c, Path(tag, start), BitConverter.GetBytes((ushort)count));
            if (data.Length < 2)
            {
                throw new InvalidDataException("Missing PLC tag type.");
            }

            ushort type = BitConverter.ToUInt16(data, 0);
            int width = type == 0xc3 ? 2 : type == 0xc4 ? 4 : 0;
            if (width == 0 || data.Length != 2 + width * count)
            {
                throw new InvalidDataException("Stacker tables must be INT or DINT arrays with the requested element count.");
            }

            return new PlcWords { Type = type, Values = Enumerable.Range(0, count).Select(i => width == 2 ? (int)BitConverter.ToInt16(data, 2 + i * width) : BitConverter.ToInt32(data, 2 + i * width)).ToArray() };
        }
        internal void Write(int start, ushort type, int[] values)
        {
            if (values == null || values.Length == 0 || !((start == 0 && values.Length == 1) || ((start == 1 || start == 21) && values.Length == 16)))
            {
                throw new InvalidDataException("Writes are restricted to heartbeat and the two stacker command banks.");
            }

            if (type != 0xc3 && type != 0xc4)
            {
                throw new InvalidDataException("Unsupported PLC integer type.");
            }

            using (var body = new MemoryStream())
            using (var writer = new BinaryWriter(body))
            {
                writer.Write(type);
                writer.Write((ushort)values.Length);
                foreach (int value in values)
                {
                    if (type == 0xc3)
                    {
                        writer.Write(checked((short)value));
                    }
                    else
                    {
                        writer.Write(value);
                    }
                }
                if (Service(0x4d, Path("XIN", start), body.ToArray()).Length != 0)
                {
                    throw new InvalidDataException("Unexpected write acknowledgement data.");
                }
            }
        }
        public void Dispose()
        {
            client.Close();
        }
    }

    internal sealed class StackerFeedback
    {
        internal int[] Input;
        internal int[] Output;
        internal DateTime CapturedUtc;
        internal List<BasketLayerSettings> Layers()
        {
            return Enumerable.Range(1, 15).Select(i => BasketLayerSettings.Create(i, (Output[16] & (1 << (i - 1))) != 0,
                Enumerable.Range(0, 8).Select(bit => (Output[i] & (1 << bit)) != 0).ToArray())).ToList();
        }
    }
    internal sealed class StackerPlcSession : IDisposable
    {
        private readonly LogixPlcConnection connection;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1);
        private readonly CancellationTokenSource stopped = new CancellationTokenSource();
        private ushort type;
        private int heartbeat;
        private DateTime lastHeartbeat;
        private int[] expectedFirst, expectedSecond;
        private readonly Func<DateTime> utcNow;
        internal StackerFeedback Feedback
        {
            get; private set;
        }
        internal bool Healthy
        {
            get; private set;
        }
        internal bool Publishing
        {
            get; private set;
        }
        internal StackerPlcSession(StackerPlcSettings settings, Func<DateTime> utcNow = null)
        {
            settings.Validate();
            connection = new LogixPlcConnection(settings.Route);
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        }
        private async Task<T> Run<T>(Func<T> action)
        {
            await gate.WaitAsync(stopped.Token);
            try
            {
                return await Task.Run(() => { stopped.Token.ThrowIfCancellationRequested(); return action(); });
            }
            catch { Healthy = false; Publishing = false; Feedback = null; connection.Dispose(); throw; }
            finally { gate.Release(); }
        }
        internal Task<StackerFeedback> ConnectAsync(StackerPlcSettings settings)
        {
            return Run(() => { connection.Connect(settings.Host, settings.Port); return Poll(); });
        }
        private StackerFeedback Poll()
        {
            var output = connection.Read("XOUT", 0, 40);
            var input = connection.Read("XIN", 0, 40);
            if (output.Type != input.Type)
            {
                throw new InvalidDataException("XIN and XOUT integer types differ.");
            }

            if (Publishing && (!expectedFirst.SequenceEqual(input.Values.Skip(1).Take(16)) || !expectedSecond.SequenceEqual(input.Values.Skip(21).Take(16))))
            {
                throw new InvalidDataException("Equipment command values changed outside this session. Command heartbeat stopped; reconcile the active controller.");
            }

            type = input.Type;
            Healthy = true;
            return Feedback = new StackerFeedback { Input = input.Values, Output = output.Values, CapturedUtc = utcNow() };
        }
        internal Task<StackerFeedback> PollAsync()
        {
            return Run(() => Poll());
        }
        internal static int[] Encode(BasketSnapshot basket)
        {
            if (basket == null)
            {
                return new int[16];
            }

            if (!basket.IsPlanned || basket.IsSchematic || !basket.WeightAvailable || double.IsNaN(basket.WeightKg) || double.IsInfinity(basket.WeightKg) || basket.WeightKg < 0
                || double.IsNaN(basket.WeightLimitKg) || double.IsInfinity(basket.WeightLimitKg) || basket.WeightLimitKg <= 0 || basket.WeightKg > basket.WeightLimitKg
                || basket.LayoutLayers == null || basket.LayoutLayers.Count == 0 || basket.LayoutLayers.Any(row => row.Layer < 1 || row.Layer > 15 || row.Notice != null || row.Spacers == null || row.Spacers.Length != 8)
                || basket.LayoutLayers.Select(row => row.Layer).Distinct().Count() != basket.LayoutLayers.Count)
            {
                throw new InvalidDataException("The legacy PLC bank supports at most 15 complete calculated layers. This plan cannot be sent.");
            }

            var result = new int[16];
            foreach (var layer in basket.LayoutLayers)
            {
                for (int bit = 0; bit < 8; bit++)
                {
                    if (layer.Spacers[bit])
                    {
                        result[layer.Layer - 1] |= 1 << bit;
                    }
                }

                if (layer.Comb > 0)
                {
                    result[15] |= 1 << (layer.Layer - 1);
                }
            }
            return result;
        }
        internal Task PublishAsync(int[] first, int[] second, CancellationToken commandToken = default(CancellationToken))
        {
            var a = (int[])first.Clone();
            var b = (int[])second.Clone();
            if (a.Length != 16 || b.Length != 16 || a.Concat(b).Any(value => value < 0 || value > 32767)
                || a.Take(15).Concat(b.Take(15)).Any(value => value > 255))
            {
                throw new InvalidDataException("Invalid stacker command bank.");
            }

            return Run(() =>
            {
                commandToken.ThrowIfCancellationRequested();
                if (!Healthy || Feedback == null || utcNow() - Feedback.CapturedUtc > TimeSpan.FromSeconds(3))
                {
                    throw new InvalidDataException("Read fresh equipment feedback before sending.");
                }
                // These writes are not a PLC transaction. A lost response can leave
                // either bank applied. Fault and require explicit reconciliation.
                Publishing = false;
                using (commandToken.Register(connection.Dispose))
                {
                    connection.Write(21, type, b);
                    commandToken.ThrowIfCancellationRequested();
                    connection.Write(1, type, a);
                    commandToken.ThrowIfCancellationRequested();
                    var observed = Poll();
                    if (!a.SequenceEqual(observed.Input.Skip(1).Take(16)) || !b.SequenceEqual(observed.Input.Skip(21).Take(16)))
                    {
                        throw new InvalidDataException("PLC accepted the write but command readback differs. Reconcile equipment state before another send.");
                    }

                    expectedFirst = a;
                    expectedSecond = b;
                    Publishing = true;
                    lastHeartbeat = utcNow();
                    return true;
                }
            });
        }
        internal Task HeartbeatAsync()
        {
            return Run(() =>
            {
                if (!Healthy || !Publishing)
                {
                    throw new InvalidDataException("No active confirmed stacker command session.");
                }

                if (utcNow() - lastHeartbeat < TimeSpan.FromSeconds(5))
                {
                    return false;
                }

                connection.Write(0, type, new[] { heartbeat = NextHeartbeat(heartbeat) });
                lastHeartbeat = utcNow();
                return true;
            });
        }
        internal static int NextHeartbeat(int current)
        {
            return current >= 10000 ? 1 : current + 1;
        }
        internal void StopPublishing()
        {
            Publishing = false;
        }
        public void Dispose()
        {
            Healthy = false;
            Publishing = false;
            Feedback = null;
            stopped.Cancel();
            connection.Dispose();
        }
    }
}
