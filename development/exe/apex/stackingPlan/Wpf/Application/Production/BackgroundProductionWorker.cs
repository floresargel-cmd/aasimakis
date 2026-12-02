using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Application;
using ApexStackPlan.Wpf.Infrastructure.Data;

namespace ApexStackPlan.Wpf
{
    internal sealed class BackgroundProductionWorker : IDisposable
    {
        private readonly IBackgroundProductionProcessor processor;
        private readonly int press;
        private readonly CancellationTokenSource lifetime;
        private readonly CancellationToken token;
        private bool busy, disposed;
        private long acknowledged;
        internal long Revision
        {
            get; private set;
        }
        internal bool NeedsRefresh
        {
            get
            {
                return Revision > acknowledged;
            }
        }
        internal BackgroundProductionWorker(IBackgroundProductionProcessor processor, int press, CancellationToken sourceToken)
        {
            this.processor = processor;
            this.press = press;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(sourceToken);
            token = lifetime.Token;
        }
        internal async Task<BackgroundProductionResult> TickAsync()
        {
            if (busy || disposed || token.IsCancellationRequested)
            {
                return null;
            }

            busy = true;
            try
            {
                var result = await processor.ProcessAsync(press, token);
                token.ThrowIfCancellationRequested();
                if (result.RefreshRequired)
                {
                    Revision++;
                }

                return result;
            }
            catch { if (!token.IsCancellationRequested) { Revision++; } throw; }
            finally
            {
                busy = false;
                if (disposed)
                {
                    lifetime.Dispose();
                }
            }
        }
        internal void AcknowledgeRefresh(long revision)
        {
            acknowledged = Math.Max(acknowledged, Math.Min(revision, Revision));
        }
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            lifetime.Cancel();
            if (!busy)
            {
                lifetime.Dispose();
            }
        }
    }
}
