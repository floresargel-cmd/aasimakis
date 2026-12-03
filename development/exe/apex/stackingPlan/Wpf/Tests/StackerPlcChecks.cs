using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class StackerPlcChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidDataException(message);
            }
        }
        private sealed class Controller : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private TcpClient accepted;
            internal readonly int[] Input = new int[40], Output = new int[40];
            internal int Writes, Reads;
            internal TaskCompletionSource<bool> WriteSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal ushort Type = 0xc3;
            internal bool WrongContext, RejectWrite, LoseWriteReply, CorruptReadback, WrappedRoute, WithholdReply;
            internal int Port
            {
                get
                {
                    return ((IPEndPoint)listener.LocalEndpoint).Port;
                }
            }
            internal Task Work;
            internal Controller()
            {
                listener.Start();
                Work = Task.Run(async () =>
                {
                    try
                    {
                        accepted = await listener.AcceptTcpClientAsync();
                        using (accepted)
                        using (var stream = accepted.GetStream())
                        {
                            while (true)
                            {
                                byte[] header = Exact(stream, 24);
                                byte[] body = Exact(stream, BitConverter.ToUInt16(header, 2));
                                ushort command = BitConverter.ToUInt16(header, 0);
                                byte[] result;
                                if (command == 0x65)
                                {
                                    result = new byte[] { 1, 0, 0, 0 };
                                }
                                else
                                {
                                    Check(command == 0x6f && BitConverter.ToUInt32(header, 4) == 0x12345678, "Unexpected simulator session.");
                                    Check(body.Length >= 16 && BitConverter.ToUInt16(body, 6) == 2 && BitConverter.ToUInt16(body, 12) == 0xb2, "Invalid request CPF.");
                                    byte[] cip = body.Skip(16).ToArray();
                                    bool routed = cip[0] == 0x52;
                                    if (routed)
                                    {
                                        int length = BitConverter.ToUInt16(cip, 8);
                                        int routeAt = 10 + length + length % 2;
                                        Check(cip[routeAt] == 1 && cip[routeAt + 1] == 0 && cip[routeAt + 2] == 1 && cip[routeAt + 3] == 0, "Incorrect route bytes.");
                                        cip = cip.Skip(10).Take(length).ToArray();
                                    }
                                    byte service = cip[0];
                                    int pathBytes = cip[1] * 2;
                                    int nameLength = cip[3];
                                    int indexAt = 4 + nameLength + nameLength % 2;
                                    Check(cip[2] == 0x91 && (nameLength == 3 || nameLength == 4) && cip[indexAt] == 0x28, "Incorrect symbolic address encoding.");
                                    string tag = Encoding.ASCII.GetString(cip, 4, nameLength);
                                    int start = cip[indexAt + 1];
                                    int dataAt = 2 + pathBytes;
                                    byte[] reply;
                                    using (var packet = new MemoryStream())
                                    using (var writer = new BinaryWriter(packet))
                                    {
                                        writer.Write((byte)(service | 0x80));
                                        writer.Write((byte)0);
                                        writer.Write((byte)(RejectWrite && service == 0x4d ? 5 : 0));
                                        writer.Write((byte)0);
                                        if (service == 0x4c)
                                        {
                                            Reads++;
                                            int count = BitConverter.ToUInt16(cip, dataAt);
                                            writer.Write(Type);
                                            for (int i = 0; i < count; i++)
                                            {
                                                int value = (tag == "XIN" ? Input : Output)[start + i];
                                                if (CorruptReadback && tag == "XIN" && Writes > 0 && start + i == 1)
                                                {
                                                    value ^= 1;
                                                }

                                                if (Type == 0xc3)
                                                {
                                                    writer.Write((short)value);
                                                }
                                                else
                                                {
                                                    writer.Write(value);
                                                }
                                            }
                                        }
                                        else
                                        {
                                            Check(service == 0x4d && tag == "XIN", "Unexpected PLC service.");
                                            if (!RejectWrite)
                                            {
                                                int width = BitConverter.ToUInt16(cip, dataAt) == 0xc3 ? 2 : 4;
                                                int count = BitConverter.ToUInt16(cip, dataAt + 2);
                                                for (int i = 0; i < count; i++)
                                                {
                                                    Input[start + i] = width == 2 ? BitConverter.ToInt16(cip, dataAt + 4 + i * width) : BitConverter.ToInt32(cip, dataAt + 4 + i * width);
                                                }

                                                Writes++;
                                                WriteSeen.TrySetResult(true);
                                                if (LoseWriteReply)
                                                {
                                                    return;
                                                }

                                                if (WithholdReply)
                                                {
                                                    await Task.Delay(3500);
                                                    return;
                                                }
                                            }
                                        }
                                        reply = packet.ToArray();
                                    }
                                    if (routed && WrappedRoute)
                                    {
                                        reply = new byte[] { 0xd2, 0, 0, 0 }.Concat(reply).ToArray();
                                    }

                                    using (var packet = new MemoryStream())
                                    using (var writer = new BinaryWriter(packet))
                                    {
                                        writer.Write(0u);
                                        writer.Write((ushort)0);
                                        writer.Write((ushort)2);
                                        writer.Write((ushort)0);
                                        writer.Write((ushort)0);
                                        writer.Write((ushort)0xb2);
                                        writer.Write((ushort)reply.Length);
                                        writer.Write(reply);
                                        result = packet.ToArray();
                                    }
                                }
                                using (var packet = new MemoryStream())
                                using (var writer = new BinaryWriter(packet))
                                {
                                    writer.Write(command);
                                    writer.Write((ushort)result.Length);
                                    writer.Write(0x12345678u);
                                    writer.Write(0u);
                                    writer.Write(BitConverter.ToUInt64(header, 12) + (WrongContext ? 1UL : 0UL));
                                    writer.Write(0u);
                                    writer.Write(result);
                                    byte[] bytes = packet.ToArray();
                                    // Fragment every reply to exercise exact stream reads.
                                    for (int i = 0; i < bytes.Length; i += 7)
                                    {
                                        stream.Write(bytes, i, Math.Min(7, bytes.Length - i));
                                    }
                                }
                            }
                        }
                    }
                    catch (EndOfStreamException) { }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                    catch (SocketException) { }
                });
            }
            private static byte[] Exact(Stream stream, int size)
            {
                byte[] data = new byte[size];
                int offset = 0;
                while (offset < size)
                {
                    int count = stream.Read(data, offset, size - offset);
                    if (count == 0)
                    {
                        throw new EndOfStreamException();
                    }

                    offset += count;
                }
                return data;
            }
            public void Dispose()
            {
                accepted?.Close();
                listener.Stop();
            }
        }
        private static StackerPlcSettings Settings(Controller controller, bool route = false)
        {
            return new StackerPlcSettings { Enabled = true, Host = "127.0.0.1", Port = controller.Port, Press = 1, Route = route ? new byte[] { 1, 0 } : new byte[0] };
        }
        private static async Task Fails(Func<Task> action, string message)
        {
            bool failed = false;
            try
            {
                await action();
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is ObjectDisposedException) { failed = true; }
            Check(failed, message);
        }
        private static BasketSnapshot Planned(int word)
        {
            return new BasketSnapshot
            {
                IsPlanned = true,
                WeightAvailable = true,
                WeightKg = 1,
                WeightLimitKg = 1000,
                LayoutLayers = new System.Collections.Generic.List<LayerPlacement> { new LayerPlacement { Layer = 1,
                    Spacers = Enumerable.Range(0, 8).Select(bit => (word & (1 << bit)) != 0).ToArray() } }
            };
        }
        private static async Task VerifyAutomaticAsync()
        {
            using (var controller = new Controller())
            {
                DateTime clock = DateTime.UtcNow;
                var settings = Settings(controller);
                using (var session = new StackerPlcSession(settings, () => clock))
                {
                    await session.ConnectAsync(settings);
                    int authorizations = 0, loads = 0;
                    bool owned = false, denied = false;
                    TaskCompletionSource<bool> authorizationWait = null;
                    Func<Task> authorize = async () => { authorizations++; if (denied) { throw new UnauthorizedAccessException("Fixture revocation"); } if (authorizationWait != null) { await authorizationWait.Task; } };
                    Func<StackerCommandPlan> capture = () => StackerCommandPlan.Capture(1, clock, new[] { Planned(1), Planned(2) });
                    Func<CancellationToken, Task<StackerCommandPlan>> fetch = token => Task.FromResult(capture());
                    using (var automatic = new AutomaticPlanPublisher(session, 1, 2, authorize, () => { owned = true; return Task.CompletedTask; },
                        () => owned = false, token => { loads++; return fetch(token); }, () => clock))
                    {
                        Check(controller.Writes == 0 && !automatic.Armed, "Automatic publishing started on a read-only connection.");
                        var mutable = Planned(1);
                        var frozen = StackerCommandPlan.Capture(1, clock, new[] { mutable });
                        mutable.LayoutLayers[0].Spacers[0] = false;
                        Check(frozen.First[0] == 1, "A staged command retained mutable drawing data.");
                        var permittedFetch = fetch;
                        fetch = token => { throw new ApexStackPlan.Wpf.Infrastructure.Data.DestinationChangeBlockedException("Fixture destination hold"); };
                        await automatic.StartAsync();
                        Check(controller.Writes == 0 && automatic.Armed && automatic.DestinationHeld && !owned,
                            "Destination hold must retain requested automatic mode without writing or retaining ownership.");
                        fetch = permittedFetch;
                        loads = 0;
                        clock = clock.AddSeconds(2);
                        await automatic.TickAsync();
                        Check(owned && automatic.Armed && controller.Writes == 2 && controller.Input[1] == 1 && controller.Input[21] == 2, "Automatic start failed to refresh, acquire and publish both banks.");
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        await automatic.TickAsync();
                        Check(controller.Writes == 2 && loads == 2, "An unchanged refreshed plan was rewritten or not refreshed.");
                        capture = () => StackerCommandPlan.Capture(1, clock, new[] { Planned(1), Planned(4) });
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        await automatic.TickAsync();
                        Check(controller.Input[21] == 4 && automatic.PublishCount == 2, "A changed future bank did not automatically publish.");
                        capture = () => StackerCommandPlan.Capture(1, clock, new[] { Planned(1) });
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        await automatic.TickAsync();
                        Check(controller.Input.Skip(21).Take(16).All(word => word == 0), "Removing the future basket retained old equipment commands.");
                        capture = () => StackerCommandPlan.Capture(1, clock, new BasketSnapshot[0]);
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        await automatic.TickAsync();
                        Check(controller.Input.Skip(1).Take(16).Concat(controller.Input.Skip(21).Take(16)).All(word => word == 0), "An empty production queue did not clear both banks.");
                        var delayed = new TaskCompletionSource<StackerCommandPlan>();
                        fetch = token => delayed.Task;
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        int before = controller.Writes;
                        clock = clock.AddSeconds(3);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        Check(controller.Writes == before + 1 && controller.Input[0] > 0 && automatic.Armed, "A slow database refresh blocked equipment heartbeat/polling.");
                        automatic.Stop();
                        Check(!owned && !automatic.Armed && !session.Publishing, "Stop retained automatic authority or heartbeat.");
                        before = controller.Writes;
                        delayed.SetResult(StackerCommandPlan.Capture(1, clock, new[] { Planned(8) }));
                        await automatic.TickAsync();
                        Check(controller.Writes == before, "A cancelled load was published after stopping.");
                        capture = () => StackerCommandPlan.Capture(1, clock, new[] { Planned(16) });
                        fetch = token => Task.FromResult(capture());
                        await automatic.StartAsync();
                        Check(controller.Input[1] == 16 && owned, "Restart reused a cancelled plan instead of a fresh load.");
                        denied = true;
                        clock = clock.AddSeconds(5);
                        await session.PollAsync();
                        before = controller.Writes;
                        bool revoked = false;
                        try
                        {
                            await automatic.TickAsync();
                        }
                        catch (UnauthorizedAccessException) { revoked = true; }
                        Check(revoked && !automatic.Armed && !session.Publishing && !owned && controller.Writes == before, "Revoked permission did not stop automatic writes and heartbeat.");
                        denied = false;
                        await automatic.StartAsync();
                        var stalled = new TaskCompletionSource<StackerCommandPlan>();
                        fetch = token => stalled.Task;
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        clock = clock.AddSeconds(16);
                        await session.PollAsync();
                        await Fails(() => automatic.TickAsync(), "Expired database data kept automatic mode active.");
                        Check(!automatic.Armed && !owned && !session.Publishing, "Stale-data failure retained command authority.");
                        stalled.SetResult(StackerCommandPlan.Capture(1, clock, new[] { Planned(32) }));
                        fetch = token => Task.FromResult(StackerCommandPlan.Capture(1, clock, new[] { Planned(1) }));
                        await automatic.StartAsync();
                        fetch = token => throw new IOException("Fixture database unavailable");
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        before = controller.Writes;
                        await Fails(() => automatic.TickAsync(), "A database refresh failure was ignored.");
                        Check(controller.Writes == before && !automatic.Armed, "A failed source refresh replayed an old command.");
                        fetch = token => Task.FromResult(StackerCommandPlan.Capture(2, clock, new[] { Planned(1) }));
                        before = controller.Writes;
                        await Fails(() => automatic.StartAsync(), "A plan for the other press was published.");
                        Check(controller.Writes == before && !owned, "A wrong-press start left a command or ownership behind.");
                        fetch = token => Task.FromResult(StackerCommandPlan.Capture(1, clock, new[] { Planned(1) }));
                        await automatic.StartAsync();
                        authorizationWait = new TaskCompletionSource<bool>();
                        clock = clock.AddSeconds(5);
                        await session.PollAsync();
                        int authorizationBefore = authorizations;
                        var inFlight = automatic.TickAsync();
                        await automatic.TickAsync();
                        Check(authorizations == authorizationBefore + 1, "Overlapping ticks duplicated command authorization.");
                        before = controller.Writes;
                        automatic.Stop();
                        authorizationWait.SetResult(true);
                        bool cancelled = false;
                        try
                        {
                            await inFlight;
                        }
                        catch (OperationCanceledException) { cancelled = true; }
                        Check(cancelled && controller.Writes == before && !session.Publishing, "Source invalidation during authorization allowed a later write.");
                    }
                }
                controller.Dispose();
                await controller.Work;
            }
            using (var controller = new Controller())
            {
                DateTime clock = DateTime.UtcNow;
                var settings = Settings(controller);
                using (var session = new StackerPlcSession(settings, () => clock))
                {
                    await session.ConnectAsync(settings);
                    int word = 1;
                    using (var automatic = new AutomaticPlanPublisher(session, 1, 2, () => Task.CompletedTask, () => Task.CompletedTask, () => { },
                        token => Task.FromResult(StackerCommandPlan.Capture(1, clock, new[] { Planned(word), Planned(word) })), () => clock))
                    {
                        await automatic.StartAsync();
                        controller.WriteSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        controller.WithholdReply = true;
                        word = 4;
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        var sending = automatic.TickAsync();
                        await controller.WriteSeen.Task;
                        automatic.Stop();
                        bool stopped = false;
                        try
                        {
                            await sending;
                        }
                        catch (Exception error) when (error is IOException || error is ObjectDisposedException || error is OperationCanceledException) { stopped = true; }
                        Check(stopped && controller.Input[1] == 1 && controller.Input[21] == 4 && !automatic.Armed && !session.Publishing,
                            "Stopping an in-flight update allowed the unsent current bank or kept the heartbeat active.");
                    }
                }
                controller.Dispose();
                await controller.Work;
            }
            using (var controller = new Controller())
            {
                DateTime clock = DateTime.UtcNow;
                var settings = Settings(controller);
                using (var session = new StackerPlcSession(settings, () => clock))
                {
                    await session.ConnectAsync(settings);
                    int word = 1;
                    using (var automatic = new AutomaticPlanPublisher(session, 1, 2, () => Task.CompletedTask, () => Task.CompletedTask, () => { },
                        token => Task.FromResult(StackerCommandPlan.Capture(1, clock, new[] { Planned(word), Planned(word) })), () => clock))
                    {
                        await automatic.StartAsync();
                        controller.LoseWriteReply = true;
                        word = 2;
                        clock = clock.AddSeconds(2);
                        await session.PollAsync();
                        await automatic.TickAsync();
                        await Fails(() => automatic.TickAsync(), "A lost automatic write acknowledgement was accepted.");
                        int before = controller.Writes;
                        await automatic.TickAsync();
                        Check(!automatic.Armed && !session.Healthy && controller.Writes == before && controller.Input[1] == 1 && controller.Input[21] == 2,
                            "An uncertain automatic update was retried or hid partial application.");
                    }
                }
                controller.Dispose();
                await controller.Work;
            }
        }
        internal static async Task VerifyAsync()
        {
            await VerifyAutomaticAsync();
            bool disabled = false;
            try
            {
                new StackerPlcSession(new StackerPlcSettings());
            }
            catch (InvalidDataException) { disabled = true; }
            Check(disabled, "Disabled settings opened a PLC session.");
            Check(StackerPlcSettings.ParseRoute("direct").Length == 0 && StackerPlcSettings.ParseRoute("1,0").SequenceEqual(new byte[] { 1, 0 }), "Route settings failed.");
            var basket = new BasketSnapshot { IsPlanned = true, WeightAvailable = true, WeightKg = 1, WeightLimitKg = 1000, LayoutLayers = new System.Collections.Generic.List<LayerPlacement>() };
            // Golden map: layer 1 spacers 1+8 => 129, layer 15 spacer 3 => 4;
            // comb bits 0+14 => 16385. Word 16 is never a spacer word.
            basket.LayoutLayers.Add(new LayerPlacement { Layer = 1, Spacers = new[] { true, false, false, false, false, false, false, true }, Comb = 1 });
            basket.LayoutLayers.Add(new LayerPlacement { Layer = 15, Spacers = new[] { false, false, true, false, false, false, false, false }, Comb = 2 });
            var encoded = StackerPlcSession.Encode(basket);
            Check(encoded[0] == 129 && encoded[14] == 4 && encoded[15] == 16385 && encoded.Skip(1).Take(13).All(value => value == 0), "Legacy command bit mapping differs.");
            basket.LayoutLayers.Add(new LayerPlacement { Layer = 16, Spacers = new bool[8] });
            bool rejected = false;
            try
            {
                StackerPlcSession.Encode(basket);
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Layer 16 was silently overwritten by the comb mask.");
            basket.LayoutLayers.RemoveAt(2);
            foreach (bool routed in new[] { false, true })
            {
                foreach (ushort type in new ushort[] { 0xc3, 0xc4 })
                {
                    using (var controller = new Controller { Type = type, WrappedRoute = routed })
                    {
                        var settings = Settings(controller, routed);
                        DateTime clock = DateTime.UtcNow;
                        using (var session = new StackerPlcSession(settings, () => clock))
                        {
                            controller.Output[1] = 5;
                            controller.Output[16] = 1;
                            var observed = await session.ConnectAsync(settings);
                            Check(controller.Writes == 0 && observed.Layers()[0].Sp1 && observed.Layers()[0].Sp3 && observed.Layers()[0].InComb, "Connecting wrote equipment or decoded feedback incorrectly.");
                            await session.PublishAsync(encoded, new int[16]);
                            Check(controller.Writes == 2 && controller.Input[1] == 129 && controller.Input[15] == 4 && controller.Input[16] == 16385 && controller.Input.Skip(21).Take(16).All(value => value == 0), "Command bank values or empty-bank clearing differ.");
                            Check(session.Publishing && session.Feedback.Output[1] == 5 && session.Feedback.Output[1] != session.Feedback.Input[1], "Feedback was invented from command acceptance.");
                            await session.HeartbeatAsync();
                            Check(controller.Writes == 2, "Heartbeat ran before its interval.");
                            clock = clock.AddSeconds(5);
                            await session.PollAsync();
                            await session.HeartbeatAsync();
                            Check(controller.Writes == 3 && controller.Input[0] == 1, "Active-session heartbeat was not written at five seconds.");
                            session.Feedback.CapturedUtc = DateTime.UtcNow.AddSeconds(-10);
                            await Fails(() => session.PublishAsync(encoded, new int[16]), "Stale feedback permitted a command.");
                            Check(!session.Healthy && !session.Publishing && session.Feedback == null, "A fault retained healthy/active state.");
                        }
                        controller.Dispose();
                        await controller.Work;
                    }
                }
            }

            for (int mode = 0; mode < 4; mode++)
            {
                using (var controller = new Controller())
                {
                    var settings = Settings(controller);
                    using (var session = new StackerPlcSession(settings))
                    {
                        await session.ConnectAsync(settings);
                        controller.RejectWrite = mode == 0;
                        controller.LoseWriteReply = mode == 1;
                        controller.CorruptReadback = mode == 2;
                        controller.WithholdReply = mode == 3;
                        await Fails(() => session.PublishAsync(encoded, encoded), "Rejected/lost/mismatched acknowledgement was accepted.");
                        Check(!session.Healthy && !session.Publishing, "A failed send kept its heartbeat active.");
                        Check(controller.Writes == (mode == 0 ? 0 : mode == 1 || mode == 3 ? 1 : 2), "A failed write was retried or an incomplete bank was hidden.");
                        if (mode == 1 || mode == 3)
                        {
                            Check(controller.Input[21] == 129 && controller.Input[1] == 0, "The fixture did not exercise an applied future bank with an unmodified current bank.");
                        }
                    }
                    controller.Dispose();
                    await controller.Work;
                }
            }

            using (var controller = new Controller { WrongContext = true })
            {
                var settings = Settings(controller);
                using (var session = new StackerPlcSession(settings))
                {
                    await Fails(() => session.ConnectAsync(settings), "Mismatched sender context accepted.");
                }

                controller.Dispose();
                await controller.Work;
            }
            Check(StackerPlcSession.NextHeartbeat(0) == 1 && StackerPlcSession.NextHeartbeat(10000) == 1, "Legacy heartbeat wrap differs.");
            using (var controller = new Controller())
            {
                var settings = Settings(controller);
                using (var session = new StackerPlcSession(settings))
                {
                    await session.ConnectAsync(settings);
                    await session.PublishAsync(encoded, new int[16]);
                    controller.Input[1] ^= 1;
                    await Fails(() => session.PollAsync(), "A competing controller's changed command did not stop the session.");
                    Check(!session.Healthy && !session.Publishing, "Competing writes retained the command heartbeat.");
                }
                controller.Dispose();
                await controller.Work;
            }
            using (var controller = new Controller())
            {
                controller.Output[1] = 129;
                controller.Output[16] = 1;
                var window = new StackerEquipmentWindow(Settings(controller), new[] { basket }, null, null, null);
                await window.ConnectAsync();
                App.RenderContent((System.Windows.FrameworkElement)window.Content, 940, 760, Path.Combine(Path.GetTempPath(), "apex-wpf-equipment.png"));
                window.Close();
                controller.Dispose();
                await controller.Work;
            }
            using (var controller = new Controller())
            {
                var settings = Settings(controller);
                int current = 1;
                var window = new StackerEquipmentWindow(settings, new[] { Planned(1) }, () => Task.CompletedTask, () => Task.CompletedTask, null,
                    token => Task.FromResult(StackerCommandPlan.Capture(1, DateTime.UtcNow, new[] { Planned(current) })), () => Task.CompletedTask, () => { }, 2);
                await window.ConnectAsync();
                await window.StartAutomaticAsync();
                Check(window.AutomaticActive && controller.Input[1] == 1, "The equipment window did not arm automatic publishing.");
                App.RenderContent((System.Windows.FrameworkElement)window.Content, 940, 860, Path.Combine(Path.GetTempPath(), "apex-wpf-automatic-equipment.png"));
                window.HoldForDestination("Fixture destination change: replace the physical basket.");
                int heldWrites = controller.Writes;
                await window.StartAutomaticAsync();
                Check(window.AutomaticActive && !window.AutomaticButton.IsEnabled && !window.SendButton.IsEnabled
                    && window.FeedbackGrid.ItemsSource != null && controller.Writes == heldWrites,
                    "Destination hold must disable sends and stop automatic publishing while retaining feedback.");
                window.ObserveDestinationStatus(new DestinationChangeStatus());
                current = 4;
                await Task.Delay(2100);
                await (Task)typeof(StackerEquipmentWindow).GetMethod("PollAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, null);
                Check(window.AutomaticActive && controller.Input[1] == 4 && controller.Writes > heldWrites,
                    "An already-active automatic session must continue with a fresh plan after verified release.");
                window.HoldForDestination("Fixture second destination change");
                window.StopPublishingButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                int stoppedWrites = controller.Writes;
                window.ObserveDestinationStatus(new DestinationChangeStatus());
                await Task.Delay(2100);
                await (Task)typeof(StackerEquipmentWindow).GetMethod("PollAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, null);
                Check(!window.AutomaticActive && controller.Writes == stoppedWrites, "An operator stop during a destination hold must cancel automatic continuation.");
                window.Invalidate("Fixture live-source change.");
                int before = controller.Writes;
                await window.ConnectAsync();
                Check(!window.AutomaticActive && controller.Writes == before, "An invalidated equipment window reconnected or resumed automatically.");
                window.Close();
                controller.Dispose();
                await controller.Work;
            }
        }
    }
}
