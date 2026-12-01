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
        internal ProductionOrder Order { get; private set; }
        internal QueueProductionRow OriginalProduction { get; private set; }
        public event PropertyChangedEventHandler PropertyChanged;
        internal event EventHandler Edited;
        public bool ProfileDirty { get; private set; }
        public bool ProductionDirty { get; private set; }
        public bool IsDirty { get { return ProfileDirty || ProductionDirty; } }
        private T Get<T>([CallerMemberName] string name = null) { object value; return values.TryGetValue(name, out value) ? (T)value : default(T); }
        private void Notify(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }
        private void Set<T>(T value, bool production, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(Get<T>(name), value)) return;
            values[name] = value; if (production) ProductionDirty = true; else ProfileDirty = true;
            Notify(name); Notify(nameof(IsDirty)); Notify(nameof(RemainingText)); Notify(nameof(RemainingCaption)); Edited?.Invoke(this, EventArgs.Empty);
        }
        private void Display<T>(string name, T value) { values[name] = value; Notify(name); }
        public string TotalText { get { return Get<string>(); } set { Set(value, true); } }
        public string AcrossText { get { return Get<string>(); } set { Set(value, true); } }
        public string TemperText { get { return Get<string>(); } set { Set(value, true); } }
        public string LengthText { get { return Get<string>(); } set { Set(value, true); } }
        public string DensityText { get { return Get<string>(); } set { Set(value, true); } }
        public bool DoubleLength { get { return Get<bool>(); } set { Set(value, true); } }
        public string AngleText { get { return Get<string>(); } set { Set(value, false); } }
        public string SpacingText { get { return Get<string>(); } set { Set(value, false); } }
        public string MultiplicityText { get { return Get<string>(); } set { Set(value, false); } }
        public bool NextBasket { get { return Get<bool>(); } set { Set(value, false); if (value) NextLayer = true; } }
        public bool NextLayer { get { return Get<bool>(); } set { Set(value, false); } }
        public bool InComb { get { return Get<bool>(); } set { Set(value, false); } }
        public bool AutomaticSpacers {
            get { return Get<bool>(); }
            set {
                Set(value, false);
                if (value) { var slots = LegacySpacerSelection.Calculate(Order.LengthMm, Order.DoubleLength); for (int i = 1; i <= 8; i++) Display("Spacer" + i, slots[i - 1]); }
                Notify(nameof(CanEditSpacerSlots));
            }
        }
        public bool Spacer1 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool Spacer2 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool Spacer3 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool Spacer4 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool Spacer5 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool Spacer6 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool Spacer7 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool Spacer8 { get { return Get<bool>(); } set { Set(value, false); } }
        public bool IsExpanded { get { return Get<bool>(); } set { Display(nameof(IsExpanded), value); } }
        public string CurrentBasketText { get { return Get<string>(); } internal set { Display(nameof(CurrentBasketText), value); } }
        public string BasketCaption { get { return Get<string>(); } internal set { Display(nameof(BasketCaption), value); } }
        public string Error { get { return Get<string>(); } internal set { Display(nameof(Error), value); } }
        public bool CanEditProfile { get { return Get<bool>(); } }
        public bool CanEditTotal { get { return Get<bool>(); } }
        public bool CanEditAcross { get { return Get<bool>(); } }
        public bool CanEditVirtual { get { return Get<bool>(); } }
        public bool CanEditDouble { get { return Get<bool>(); } }
        public bool CanSaveProduction { get { return Get<bool>(); } }
        public bool CanEditSpacerSlots { get { return CanEditProfile && !AutomaticSpacers; } }
        public string RemainingCaption { get { return Difference() < 0 ? "Over Produce Quantity" : "Remaining Quantity To Produce"; } }
        public string RemainingText { get { return Math.Abs(Difference()).ToString(CultureInfo.CurrentCulture); } }
        private long Difference() { int total, across; return int.TryParse(TotalText, out total) && int.TryParse(AcrossText, out across) ? (long)total - across : 0; }

        internal ProductionDetailsDraft(ProductionOrder order, ProfilePreviewSettings profile)
        {
            Order = order.Copy(); Order.DetailsDraft = null;
            OriginalProduction = order.QueueSource?.Copy() ?? new QueueProductionRow { Id = order.Id, So = order.So, Die = order.Die, Press = order.Press,
                Total = order.Required, InBaskets = order.Stacked, Length = order.LengthMm, Density = order.LinearDensity, Temper = order.Temper, DoubleLengthCode = order.DoubleLength ? 2 : 1 };
            var source = OriginalProduction;
            values[nameof(TotalText)] = source.Total.ToString(); values[nameof(AcrossText)] = source.InBaskets.ToString();
            values[nameof(TemperText)] = source.Temper ?? ""; values[nameof(LengthText)] = source.Length.ToString(); values[nameof(DensityText)] = source.Density.ToString("0.00", CultureInfo.CurrentCulture);
            values[nameof(DoubleLength)] = source.DoubleLengthCode == 2;
            values[nameof(AngleText)] = profile.Angle.ToString(CultureInfo.CurrentCulture); values[nameof(SpacingText)] = profile.Spacing.ToString(CultureInfo.CurrentCulture);
            values[nameof(MultiplicityText)] = profile.Multiplicity.ToString(); values[nameof(InComb)] = profile.InComb;
            values[nameof(NextBasket)] = order.OnNextBasket; values[nameof(NextLayer)] = order.OnNextLayer;
            values[nameof(AutomaticSpacers)] = profile.AutomaticSpacers;
            var slots = profile.AutomaticSpacers ? LegacySpacerSelection.Calculate(order.LengthMm, order.DoubleLength) : profile.Spacers;
            for (int i = 1; i <= 8; i++) values["Spacer" + i] = slots[i - 1];
            foreach (var pair in values.Where(pair => pair.Value is string)) initial[pair.Key] = (string)pair.Value;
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
            profile = null; flags = null; double angle, spacing; int multiplicity;
            if (!double.TryParse(AngleText, NumberStyles.Float, CultureInfo.CurrentCulture, out angle) || !double.TryParse(SpacingText, NumberStyles.Float, CultureInfo.CurrentCulture, out spacing)
                || !int.TryParse(MultiplicityText, out multiplicity)) { Error = "Enter a numeric angle and whole numbers for spacing and multiplicity."; return false; }
            var candidate = new ProfilePreviewSettings { Angle = angle, Spacing = spacing, Multiplicity = multiplicity, InComb = InComb, AutomaticSpacers = AutomaticSpacers,
                Spacers = Enumerable.Range(1, 8).Select(i => Get<bool>("Spacer" + i)).ToArray() };
            try { candidate.Validate(); } catch (InvalidDataException error) { Error = error.Message; return false; }
            profile = candidate; flags = new OrderPreviewSettings { NextBasket = NextBasket, NextLayer = NextLayer }; Error = ""; return true;
        }
        internal bool CalculateSpacers()
        {
            if (!CanEditProfile) { Error = "Your current permissions do not allow spacer changes."; return false; }
            int length;
            if (!int.TryParse(LengthText, out length) || length <= 0) { Error = "Enter a positive profile length before calculating spacers."; return false; }
            var slots = LegacySpacerSelection.Calculate(length, DoubleLength);
            AutomaticSpacers = false;
            for (int i = 1; i <= 8; i++) Set(slots[i - 1], false, "Spacer" + i);
            Error = "";
            return true;
        }
        internal bool ReadProduction(out QueueProductionRow desired)
        {
            desired = OriginalProduction.Copy(); int total, across, length; double density;
            if (!int.TryParse(TotalText, out total) || !int.TryParse(AcrossText, out across) || !int.TryParse(LengthText, out length)
                || !double.TryParse(DensityText, NumberStyles.Float, CultureInfo.CurrentCulture, out density)) { Error = "Enter valid production quantities, length and die weight."; return false; }
            if (TotalText != initial[nameof(TotalText)]) desired.Total = total;
            if (AcrossText != initial[nameof(AcrossText)]) desired.InBaskets = across;
            if (LengthText != initial[nameof(LengthText)]) desired.Length = length;
            if (DensityText != initial[nameof(DensityText)]) desired.Density = density;
            if (TemperText != initial[nameof(TemperText)]) desired.Temper = (TemperText ?? "").Trim();
            if (DoubleLength != (OriginalProduction.DoubleLengthCode == 2)) desired.DoubleLengthCode = DoubleLength ? 2 : 1;
            return true;
        }
        internal void ProfileApplied() { ProfileDirty = false; Notify(nameof(IsDirty)); Edited?.Invoke(this, EventArgs.Empty); }
        internal void ProductionSaved() { ProductionDirty = false; Notify(nameof(IsDirty)); Edited?.Invoke(this, EventArgs.Empty); }
    }
}
