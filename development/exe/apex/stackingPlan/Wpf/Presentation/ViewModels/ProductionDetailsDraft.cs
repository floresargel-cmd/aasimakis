using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace ApexStackPlan.Wpf
{
    public sealed class ProductionDetailsDraft : INotifyPropertyChanged
    {
        private readonly Dictionary<string, object> values = new Dictionary<string, object>();
        private readonly Dictionary<string, string> initial = new Dictionary<string, string>();
        private readonly double originalAngle;
        internal ProductionOrder Order
        {
            get; private set;
        }
        internal QueueProductionRow OriginalProduction
        {
            get; private set;
        }
        public event PropertyChangedEventHandler PropertyChanged;
        internal event EventHandler Edited;
        public bool ProfileDirty
        {
            get; private set;
        }
        public bool ProductionDirty
        {
            get; private set;
        }
        internal bool AutomaticSaveBlocked
        {
            get; set;
        }
        public bool IsDirty
        {
            get
            {
                return ProfileDirty || ProductionDirty;
            }
        }
        private T Get<T>([CallerMemberName] string name = null)
        {
            object value;
            return values.TryGetValue(name, out value) ? (T)value : default(T);
        }
        private void Notify(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
        private void Set<T>(T value, bool production, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(Get<T>(name), value))
            {
                return;
            }

            values[name] = value;
            if (production)
            {
                ProductionDirty = true;
            }
            else
            {
                ProfileDirty = true;
            }

            Notify(name);
            Notify(nameof(IsDirty));
            Notify(nameof(RemainingText));
            Notify(nameof(RemainingCaption));
            Edited?.Invoke(this, EventArgs.Empty);
        }
        private void Display<T>(string name, T value)
        {
            values[name] = value;
            Notify(name);
        }
        public string TotalText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                Set(value, true);
            }
        }
        public string AcrossText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                Set(value, true);
            }
        }
        public IReadOnlyList<string> TemperChoices
        {
            get; internal set;
        }
        public string SelectedTemper
        {
            get
            {
                return TemperText;
            }
            set
            {
                if (value != null)
                {
                    TemperText = value;
                }
            }
        }
        public string TemperText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                Set(value, true);
            }
        }
        public string LengthText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                bool changed = value != LengthText;
                Set(value, true);
                int length;
                if (changed && int.TryParse(value, out length) && length > 0)
                {
                    DoubleLength = length < 3352.8;
                }
            }
        }
        public string DensityText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                Set(value, true);
            }
        }
        public bool DoubleLength
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                bool changed = value != DoubleLength;
                Set(value, true);
                if (changed)
                {
                    int length;
                    if (int.TryParse(LengthText, out length) && length > 0)
                    {
                        var slots = LegacySpacerSelection.Calculate(length, value);
                        Set(false, false, nameof(AutomaticSpacers));
                        Notify(nameof(CanEditSpacerSlots));
                        for (int i = 1; i <= 8; i++)
                        {
                            Set(slots[i - 1], false, "Spacer" + i);
                        }
                    }
                }
            }
        }
        public string AngleText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                Set(value, false);
            }
        }
        public string SpacingText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                Set(value, false);
            }
        }
        public string MultiplicityText
        {
            get
            {
                return Get<string>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool NextBasket
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
                if (value)
                {
                    NextLayer = true;
                }
            }
        }
        public bool NextLayer
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool InComb
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool AutomaticSpacers
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
                if (value)
                {
                    int length;
                    if (!int.TryParse(LengthText, out length) || length <= 0)
                    {
                        length = Order.LengthMm;
                    }

                    var slots = LegacySpacerSelection.Calculate(length, DoubleLength);
                    for (int i = 1; i <= 8; i++)
                    {
                        Display("Spacer" + i, slots[i - 1]);
                    }
                }
                Notify(nameof(CanEditSpacerSlots));
            }
        }
        public bool Spacer1
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool Spacer2
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool Spacer3
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool Spacer4
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool Spacer5
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool Spacer6
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool Spacer7
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool Spacer8
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Set(value, false);
            }
        }
        public bool IsExpanded
        {
            get
            {
                return Get<bool>();
            }
            set
            {
                Display(nameof(IsExpanded), value);
            }
        }
        public string CurrentBasketText
        {
            get
            {
                return Get<string>();
            }
            internal set
            {
                Display(nameof(CurrentBasketText), value);
            }
        }
        public string BasketCaption
        {
            get
            {
                return Get<string>();
            }
            internal set
            {
                Display(nameof(BasketCaption), value);
            }
        }
        public string Error
        {
            get
            {
                return Get<string>();
            }
            internal set
            {
                Display(nameof(Error), value);
            }
        }
        public bool CanEditProfile
        {
            get
            {
                return Get<bool>();
            }
        }
        public bool CanEditTotal
        {
            get
            {
                return Get<bool>();
            }
        }
        public bool CanEditAcross
        {
            get
            {
                return Get<bool>();
            }
        }
        public bool CanEditVirtual
        {
            get
            {
                return Get<bool>();
            }
        }
        public bool CanEditDouble
        {
            get
            {
                return Get<bool>();
            }
        }
        public bool CanSaveProduction
        {
            get
            {
                return Get<bool>();
            }
        }
        public bool CanEditSpacerSlots
        {
            get
            {
                return CanEditProfile && !AutomaticSpacers;
            }
        }
        public string RemainingCaption
        {
            get
            {
                return Difference() < 0 ? "Over Produce Quantity" : "Remaining Quantity To Produce";
            }
        }
        public string RemainingText
        {
            get
            {
                return Math.Abs(Difference()).ToString(CultureInfo.CurrentCulture);
            }
        }
        private long Difference()
        {
            int total, across;
            return int.TryParse(TotalText, out total) && int.TryParse(AcrossText, out across) ? (long)total - across : 0;
        }

        internal ProductionDetailsDraft(ProductionOrder order, ProfilePreviewSettings profile)
        {
            originalAngle = profile.Angle;
            Order = order.Copy();
            Order.DetailsDraft = null;
            OriginalProduction = order.QueueSource?.Copy() ?? new QueueProductionRow
            {
                Id = order.Id,
                So = order.So,
                Die = order.Die,
                Press = order.Press,
                Total = order.Required,
                InBaskets = order.Stacked,
                Length = order.LengthMm,
                Density = order.LinearDensity,
                Temper = order.Temper,
                DoubleLengthCode = order.DoubleLength ? 2 : 1
            };
            var source = OriginalProduction;
            values[nameof(TotalText)] = source.Total.ToString();
            values[nameof(AcrossText)] = source.InBaskets.ToString();
            values[nameof(TemperText)] = source.Temper ?? "";
            values[nameof(LengthText)] = source.Length.ToString();
            values[nameof(DensityText)] = source.Density.ToString("0.00", CultureInfo.CurrentCulture);
            values[nameof(DoubleLength)] = LegacyProductionRules.IsDouble(source.DoubleLengthCode, source.Length);
            values[nameof(AngleText)] = profile.Angle.ToString(CultureInfo.CurrentCulture);
            values[nameof(SpacingText)] = profile.Spacing.ToString(CultureInfo.CurrentCulture);
            values[nameof(MultiplicityText)] = profile.Multiplicity.ToString();
            values[nameof(InComb)] = profile.InComb;
            values[nameof(NextBasket)] = order.OnNextBasket;
            values[nameof(NextLayer)] = order.OnNextLayer;
            values[nameof(AutomaticSpacers)] = profile.AutomaticSpacers;
            var slots = profile.AutomaticSpacers ? LegacySpacerSelection.Calculate(source.Length, LegacyProductionRules.IsDouble(source.DoubleLengthCode, source.Length)) : profile.Spacers;
            for (int i = 1; i <= 8; i++)
            {
                values["Spacer" + i] = slots[i - 1];
            }

            foreach (var pair in values.Where(pair => pair.Value is string))
            {
                initial[pair.Key] = (string)pair.Value;
            }

            CurrentBasketText = "0";
        }
        internal void SetPermissions(OperatorSession user, bool ready, bool connected)
        {
            bool office = user?.Has(OperatorRole.Office) == true;
            Display(nameof(CanEditProfile), ready && (user == null || office));
            Display(nameof(CanEditTotal), ready && connected && user?.Has(OperatorRole.Office | OperatorRole.Stacker) == true);
            Display(nameof(CanEditAcross), ready && connected && user?.Has(OperatorRole.Stacker) == true);
            Display(nameof(CanEditVirtual), ready && connected && office && OriginalProduction.IsVirtual);
            Display(nameof(CanEditDouble), ready && connected && office);
            Display(nameof(CanSaveProduction), ready && connected && Order.QueueSource != null && user != null && (office || user.Has(OperatorRole.Stacker)));
            Notify(nameof(CanEditSpacerSlots));
        }
        internal bool ReadProfile(out ProfilePreviewSettings profile, out OrderPreviewSettings flags)
        {
            profile = null;
            flags = null;
            double angle, spacing;
            int multiplicity;
            if (!double.TryParse(AngleText, NumberStyles.Float, CultureInfo.CurrentCulture, out angle) || !double.TryParse(SpacingText, NumberStyles.Float, CultureInfo.CurrentCulture, out spacing)
                || !int.TryParse(MultiplicityText, out multiplicity))
            {
                Error = "Enter a numeric angle and whole numbers for spacing and multiplicity.";
                return false;
            }
            var candidate = new ProfilePreviewSettings
            {
                Angle = AngleText == initial[nameof(AngleText)] ? originalAngle : Math.Round(angle, 2, MidpointRounding.AwayFromZero),
                Spacing = spacing,
                Multiplicity = multiplicity,
                InComb = InComb,
                AutomaticSpacers = AutomaticSpacers,
                Spacers = Enumerable.Range(1, 8).Select(i => Get<bool>("Spacer" + i)).ToArray()
            };
            try
            {
                candidate.Validate();
            }
            catch (InvalidDataException error) { Error = error.Message; return false; }
            profile = candidate;
            flags = new OrderPreviewSettings { NextBasket = NextBasket, NextLayer = NextLayer };
            Error = "";
            return true;
        }
        internal bool CalculateSpacers()
        {
            if (!CanEditProfile)
            {
                Error = "Your current permissions do not allow spacer changes.";
                return false;
            }
            int length;
            if (!int.TryParse(LengthText, out length) || length <= 0)
            {
                Error = "Enter a positive profile length before calculating spacers.";
                return false;
            }
            var slots = LegacySpacerSelection.Calculate(length, DoubleLength);
            AutomaticSpacers = false;
            for (int i = 1; i <= 8; i++)
            {
                Set(slots[i - 1], false, "Spacer" + i);
            }

            Error = "";
            return true;
        }
        internal bool ReadProduction(out QueueProductionRow desired)
        {
            desired = OriginalProduction.Copy();
            int total, across, length;
            double density;
            if (!int.TryParse(TotalText, out total) || !int.TryParse(AcrossText, out across) || !int.TryParse(LengthText, out length)
                || !double.TryParse(DensityText, NumberStyles.Float, CultureInfo.CurrentCulture, out density))
            {
                Error = "Enter valid production quantities, length and die weight.";
                return false;
            }
            if (TotalText != initial[nameof(TotalText)])
            {
                desired.Total = total;
            }

            if (AcrossText != initial[nameof(AcrossText)])
            {
                desired.InBaskets = across;
            }

            if (LengthText != initial[nameof(LengthText)])
            {
                desired.Length = length;
            }

            if (DensityText != initial[nameof(DensityText)])
            {
                desired.Density = Math.Round(density, 2, MidpointRounding.AwayFromZero);
            }

            if (TemperText != initial[nameof(TemperText)])
            {
                desired.Temper = (TemperText ?? "").Trim();
            }

            if (DoubleLength != (LegacyProductionRules.IsDouble(OriginalProduction.DoubleLengthCode, OriginalProduction.Length)))
            {
                desired.DoubleLengthCode = DoubleLength ? 2 : 1;
            }

            return true;
        }
        internal void ProfileApplied()
        {
            ProfileDirty = false;
            Notify(nameof(IsDirty));
            Edited?.Invoke(this, EventArgs.Empty);
        }
        internal bool ReadLiveEdit(ProductionPreviewContext context, int press, out QueueProductionRow desired, out DatabaseEditBatch batch)
        {
            batch = new DatabaseEditBatch();
            if (!ReadProduction(out desired))
            {
                return false;
            }

            if (!ProfileDirty)
            {
                return true;
            }

            ProfilePreviewSettings profile;
            OrderPreviewSettings flags;
            if (!ReadProfile(out profile, out flags))
            {
                return false;
            }

            if (profile.AutomaticSpacers || !profile.Spacers.Any(value => value))
            {
                profile.Spacers = LegacySpacerSelection.Calculate(desired.Length, LegacyProductionRules.IsDouble(desired.DoubleLengthCode, desired.Length));
                profile.AutomaticSpacers = false;
            }
            batch = DatabaseEditBatch.Create(new PreviewEdits().With(Order, profile, flags, context), press);
            return true;
        }
        internal void ProductionSaved()
        {
            ProductionDirty = false;
            Notify(nameof(IsDirty));
            Edited?.Invoke(this, EventArgs.Empty);
        }
    }
}
