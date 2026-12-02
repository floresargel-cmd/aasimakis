using System;
using System.IO;
using System.Linq;

namespace ApexStackPlan.Wpf.Domain
{
    internal interface IProductionEditValidator
    {
        void Validate(QueueProductionRow original, QueueProductionRow desired, OperatorRole roles);
    }

    internal sealed class ProductionEditValidator : IProductionEditValidator
    {
        internal static readonly IProductionEditValidator Default = new ProductionEditValidator();
        public void Validate(QueueProductionRow original, QueueProductionRow desired, OperatorRole roles)
        {
            if (original.Press != 1 && original.Press != 2)
            {
                throw new InvalidDataException("Select Press 1 or Press 2.");
            }

            if (desired.Status < -1 || desired.Status > 2 || (desired.Total < 0 && desired.Total != original.Total) || (desired.InBaskets < 0 && desired.InBaskets != original.InBaskets)
                || (desired.Length < 1 && desired.Length != original.Length)
                || (desired.Density != original.Density && (double.IsNaN(desired.Density) || double.IsInfinity(desired.Density) || desired.Density < 0.1 || desired.Density > float.MaxValue))
                || (desired.Temper != original.Temper && (string.IsNullOrWhiteSpace(desired.Temper) || desired.Temper.Length > 16))
                || (desired.DoubleLengthCode != original.DoubleLengthCode && (desired.DoubleLengthCode < 1 || desired.DoubleLengthCode > 2)))
            {
                throw new InvalidDataException("Enter valid status, nonnegative quantities, a positive length, density of at least 0.1, and a temper of up to 16 characters.");
            }

            var before = original.Values();
            foreach (var value in desired.Values().Where(value => !Same(value.Key, before[value.Key], value.Value)))
            {
                switch (value.Key)
                {
                    case "status":
                        if (desired.Status == 1)
                        {
                            OperatorSession.Require(roles, OperatorRole.Press);
                        }

                        if (desired.Status == 2)
                        {
                            OperatorSession.Require(roles, OperatorRole.Stacker);
                        }

                        if (desired.Status == -1)
                        {
                            throw new InvalidDataException("Use Scheduled to activate an initial production row.");
                        }

                        break;
                    case "totalQuantity":
                        OperatorSession.Require(roles, OperatorRole.Office | OperatorRole.Stacker);
                        break;
                    case "quantityInBaskets":
                        OperatorSession.Require(roles, OperatorRole.Stacker);
                        break;
                    case "temper":
                    case "length":
                    case "linearDencity":
                        OperatorSession.Require(roles, OperatorRole.Office);
                        if (!original.IsVirtual)
                        {
                            throw new UnauthorizedAccessException("Temper, length and density are imported for this order. Only virtual production can edit them.");
                        }

                        break;
                    default:
                        OperatorSession.Require(roles, OperatorRole.Office);
                        break;
                }
            }

        }
        private static bool Same(string field, object left, object right)
        {
            if (left is string || right is string)
            {
                return string.Equals(Convert.ToString(left).Trim(), Convert.ToString(right).Trim(), StringComparison.Ordinal);
            }

            if (field == "linearDencity")
            {
                return Convert.ToSingle(left) == Convert.ToSingle(right);
            }

            return Convert.ToInt64(left) == Convert.ToInt64(right);
        }
    }
}
