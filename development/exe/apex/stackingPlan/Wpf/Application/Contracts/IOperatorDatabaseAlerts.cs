using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal interface IOperatorDatabaseAlerts
    {
        event Action<Exception> DatabaseFailed;
        event Action DatabaseRecovered;
    }
}
