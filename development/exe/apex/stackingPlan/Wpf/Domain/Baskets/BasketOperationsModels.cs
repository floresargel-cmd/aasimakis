using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ApexStackPlan.Wpf
{
    internal sealed class BasketInventoryItem
    {
        public int Id
        {
            get; set;
        }
        public int Number
        {
            get; set;
        }
        public int Type
        {
            get; set;
        }
        public int FillGeneration
        {
            get; set;
        }
        public int PositionId
        {
            get; set;
        }
        public int PositionNumber
        {
            get; set;
        }
        public int PositionIndex
        {
            get; set;
        }
        public string Location
        {
            get; set;
        }
        public int Locked
        {
            get; set;
        }
        public int TargetNumber
        {
            get; set;
        }
        public int TargetIndex
        {
            get; set;
        }
        public string Display
        {
            get
            {
                return "Basket " + Number + " · " + (string.IsNullOrWhiteSpace(Location) ? "No assigned location" : Location);
            }
        }
        public string Signature
        {
            get
            {
                return string.Join("|", Id, Number, Type, FillGeneration, PositionId, PositionNumber, PositionIndex, Locked, TargetNumber, TargetIndex);
            }
        }
    }
    internal sealed class BasketLayerSettings : INotifyPropertyChanged
    {
        public int Layer
        {
            get; set;
        }
        private bool onComb;
        private bool[] slots = new bool[8];
        public event PropertyChangedEventHandler PropertyChanged;
        public bool InComb
        {
            get
            {
                return onComb;
            }
            set
            {
                onComb = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InComb)));
            }
        }
        private void Set(int slot, bool value)
        {
            slots[slot] = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Sp" + (slot + 1)));
        }
        public bool Sp1
        {
            get
            {
                return slots[0];
            }
            set
            {
                Set(0, value);
            }
        }
        public bool Sp2
        {
            get
            {
                return slots[1];
            }
            set
            {
                Set(1, value);
            }
        }
        public bool Sp3
        {
            get
            {
                return slots[2];
            }
            set
            {
                Set(2, value);
            }
        }
        public bool Sp4
        {
            get
            {
                return slots[3];
            }
            set
            {
                Set(3, value);
            }
        }
        public bool Sp5
        {
            get
            {
                return slots[4];
            }
            set
            {
                Set(4, value);
            }
        }
        public bool Sp6
        {
            get
            {
                return slots[5];
            }
            set
            {
                Set(5, value);
            }
        }
        public bool Sp7
        {
            get
            {
                return slots[6];
            }
            set
            {
                Set(6, value);
            }
        }
        public bool Sp8
        {
            get
            {
                return slots[7];
            }
            set
            {
                Set(7, value);
            }
        }
        public bool Active
        {
            get
            {
                return slots.Any(value => value);
            }
        }
        internal bool[] Slots
        {
            get
            {
                return (bool[])slots.Clone();
            }
        }
        internal static BasketLayerSettings Create(int layer, bool inComb, bool[] values)
        {
            return new BasketLayerSettings { Layer = layer, onComb = inComb, slots = (bool[])values.Clone() };
        }
        internal BasketLayerSettings Copy()
        {
            return Create(Layer, InComb, slots);
        }
        internal string Signature
        {
            get
            {
                return Layer + ":" + (InComb ? "1" : "0") + ":" + string.Concat(slots.Select(value => value ? "1" : "0"));
            }
        }
        internal static string Describe(IEnumerable<BasketLayerSettings> rows)
        {
            return string.Join(";", rows.Where(row => row.Active).OrderBy(row => row.Layer).Select(row => row.Signature));
        }
    }
    internal sealed class BasketQuantityEntry
    {
        public int ProductionId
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
        public int AlreadyInBaskets
        {
            get; set;
        }
        public int QuantityToAdd
        {
            get; set;
        }
        public string QuantitySource
        {
            get; set;
        }
        internal QueueProductionRow Original;
        internal double WeightPerPiece;
        internal int Multiplicity;
        internal BasketQuantityEntry Copy()
        {
            var copy = (BasketQuantityEntry)MemberwiseClone();
            copy.Original = Original?.Copy();
            return copy;
        }
    }
    internal sealed class BasketOperationSnapshot
    {
        public int Press;
        public BasketInventoryItem Basket;
        public string OriginalSpacerSignature;
        public string LoadSignature;
        public List<BasketLayerSettings> Layers;
        public List<BasketQuantityEntry> Quantities;
        public int UnresolvedOrders;
        public bool PendingFeedAvailable;
        public bool CompletionAllowed;
    }
    internal sealed class BasketOperationRequest
    {
        public BasketOperationSnapshot Snapshot;
        public List<BasketLayerSettings> Layers;
        public List<BasketQuantityEntry> Quantities;
        public bool Complete;
        public double MaxWeight;
        public double SpacerWeight;
        public Guid OperationId = Guid.NewGuid();
        internal void Validate()
        {
            if (Snapshot == null || Snapshot.Basket == null || Snapshot.Basket.Id <= 0 || Snapshot.Basket.Number <= 0 || Snapshot.Basket.Type != 1 || (Snapshot.Press != 1 && Snapshot.Press != 2))
            {
                throw new InvalidDataException("Select a normal production basket and a valid press.");
            }

            if (Layers == null || Layers.Count > 20 || Layers.Any(row => row.Layer < 1 || row.Layer > 20) || Layers.Select(row => row.Layer).Distinct().Count() != Layers.Count)
            {
                throw new InvalidDataException("Basket layouts support layers 1–20 without duplicates.");
            }

            var active = Layers.Where(row => row.Active).OrderBy(row => row.Layer).ToArray();
            for (int i = 0; i < active.Length; i++)
            {
                if (active[i].Layer != i + 1)
                {
                    throw new InvalidDataException("Spacer layers must start at 1 and have no gaps.");
                }
            }

            if (Layers.Any(row => row.InComb && !row.Active))
            {
                throw new InvalidDataException("Select spacer positions for each comb layer, or clear its On comb setting.");
            }

            if (!Complete)
            {
                return;
            }

            if (!Snapshot.CompletionAllowed || Snapshot.UnresolvedOrders > 0)
            {
                throw new InvalidDataException("Only the first planned basket with resolved production orders can be confirmed ready.");
            }

            if (Quantities == null || Quantities.Count == 0 || Quantities.Any(row => row.QuantityToAdd < 0) || !Quantities.Any(row => row.QuantityToAdd > 0))
            {
                throw new InvalidDataException("Enter at least one positive quantity to add.");
            }

            if (Quantities.Select(row => row.ProductionId).Distinct().Count() != Quantities.Count || Quantities.Any(row => row.Original == null || row.ProductionId != row.Original.Id || row.Original.Press != Snapshot.Press))
            {
                throw new InvalidDataException("Each quantity must match a captured production order on this press.");
            }

            double weight = active.Sum(row => row.Slots.Count(value => value) * SpacerWeight);
            foreach (var row in Quantities.Where(row => row.QuantityToAdd > 0))
            {
                if (row.WeightPerPiece <= 0 || double.IsNaN(row.WeightPerPiece) || double.IsInfinity(row.WeightPerPiece))
                {
                    throw new InvalidDataException("Weight data is unavailable for die " + row.Die + ".");
                }

                if (row.Original.InBaskets < 0 || (long)row.Original.InBaskets + row.QuantityToAdd > int.MaxValue)
                {
                    throw new InvalidDataException("A production quantity would exceed the supported counter range.");
                }

                weight += row.QuantityToAdd * row.WeightPerPiece;
            }
            if (MaxWeight <= 0 || SpacerWeight <= 0 || double.IsNaN(MaxWeight) || double.IsInfinity(MaxWeight) || double.IsNaN(SpacerWeight) || double.IsInfinity(SpacerWeight) || weight > MaxWeight + 0.000001)
            {
                throw new InvalidDataException("The confirmed quantities and spacers exceed the basket weight limit.");
            }
        }
    }
}
