using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class OperatorAlert
    {
        internal BasketSnapshot EvidenceBasket { get; set; }
        public DateTime Time
        {
            get; set;
        }
        public string Key
        {
            get; set;
        }
        public string Severity
        {
            get; set;
        }
        public string Message
        {
            get; set;
        }
        public int Press
        {
            get; set;
        }
        public bool Active
        {
            get; set;
        }
        public bool Acknowledged
        {
            get; set;
        }
        public string Email
        {
            get; set;
        }
        public string State
        {
            get
            {
                return !Active ? "Resolved" : Acknowledged ? "Acknowledged · Active" : "Active";
            }
        }
        public string Details
        {
            get
            {
                return Time.ToString("yyyy-MM-dd HH:mm:ss") + " · " + Severity + " · Press " + Press + " · " + State + "\n" + Message + "\nEmail: " + Email;
            }
        }
    }
}
