using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class EditConflictException : Exception
    {
        public EditConflictException(string message) : base(message) { }
    }
}
