using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class BackgroundProductionResult
    {
        internal int Activated, Reordered, Synchronized;
        internal bool Busy, RefreshRequired;
        internal string Notice;
    }
}
