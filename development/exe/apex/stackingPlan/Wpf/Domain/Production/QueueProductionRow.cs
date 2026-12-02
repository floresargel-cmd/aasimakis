using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class QueueProductionRow
    {
        public int Id
        {
            get; set;
        }
        public string So
        {
            get; set;
        }
        public int Die
        {
            get; set;
        }
        public int Press
        {
            get; set;
        }
        public int Sequence
        {
            get; set;
        }
        public int Status
        {
            get; set;
        }
        public int Total
        {
            get; set;
        }
        public int InBaskets
        {
            get; set;
        }
        public string Temper
        {
            get; set;
        }
        public int Length
        {
            get; set;
        }
        public double Density
        {
            get; set;
        }
        public int DoubleLengthCode
        {
            get; set;
        }
        public bool IsVirtual
        {
            get; set;
        }
        public bool NextLayer
        {
            get; set;
        }
        public bool NextBasket
        {
            get; set;
        }
        public string StatusText
        {
            get
            {
                return Status == 0 ? "Scheduled" : Status == 1 ? "On press" : Status == 2 ? "Finished" : Status == -1 ? "Initial" : "Pending";
            }
        }
        public QueueProductionRow Copy()
        {
            return (QueueProductionRow)MemberwiseClone();
        }
        internal Dictionary<string, object> Values()
        {
            return new Dictionary<string, object> { { "status", Status }, { "totalQuantity", Total }, { "quantityInBaskets", InBaskets },
            { "temper", Temper ?? "" }, { "length", Length }, { "linearDencity", Density }, { "doubleLength", DoubleLengthCode } };
        }
    }
}
