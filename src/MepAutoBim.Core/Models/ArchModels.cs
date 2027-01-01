using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace MepAutoBim.Core.Models
{
    public enum RoomActivityKind
    {
        Office = 0,
        Corridor = 1,
        Lobby = 2,
        Parking = 3,
        Kitchen = 4,
        Toilet = 5,
        ElectricalOrMech = 6,
        Storage = 7,
        StairEnclosure = 8,
        RetailOrHall = 9,
        General = 10,
        Restaurant = 11,
        Bedroom = 12,
        Clinic = 13
    }

    public enum SuppressionSystemKind
    {
        WaterSprinklers = 0, // رشاشات مياه عادية (NFPA 13)
        CO2 = 1,             // غاز ثاني أكسيد الكربون CO2 (NFPA 12 — غرف الكهرباء والمولدات)
        FM200 = 2,           // FM-200 / HFC-227ea (NFPA 2001)
        Novec1230 = 3        // Novec 1230 / FK-5-1-12 (NFPA 2001)
    }

    public enum RoomHvacSystemKind
    {
        CentralAHU = 0,     // Served by Roof Air Handling Unit + Vertical Riser + Chiller Plant
        DuctedSplit = 1,    // Room Ducted Split FCU + Supply/Return Diffusers + Roof ODU
        WallSplit = 2,      // Wall-Mounted Split AC (Max 3.0 TR/unit) + Roof ODU
        Unconditioned = 3,  // No Cooling (Stairs / Toilets / Shafts / Parking)
        ChilledWaterFCU = 4 // Water-Cooled Chilled Water FCU fed by CHWS/CHWR Risers from Roof Chiller
    }

    public enum RoomFireProtectionKind
    {
        None = 0,       // No sprinkler/gas system required (left blank in schedule)
        Sprinklers = 1, // Wet Pipe Sprinklers (NFPA 13)
        CO2 = 2,        // CO2 Total Flooding (NFPA 12)
        FM200 = 3,      // FM-200 Clean Agent (NFPA 2001)
        Novec1230 = 4   // Novec 1230 Clean Agent (NFPA 2001)
    }

    public enum CadUnitKind
    {
        Millimeters = 0,
        Meters = 1
    }

    public class CadFloorImportSpec : INotifyPropertyChanged
    {
        private string _levelName = "Ground Floor";
        private double _floorToFloorHeightM = 4.0;
        private double _computedElevationM = 0.0;
        private double _slabThicknessMm = 250.0;

        public string CadFilePath { get; set; } = "";
        public string CadFileName => string.IsNullOrEmpty(CadFilePath) ? "" : System.IO.Path.GetFileName(CadFilePath);

        public string LevelName
        {
            get => _levelName;
            set { _levelName = value ?? "Level"; Notify(nameof(LevelName)); }
        }

        public double FloorToFloorHeightM
        {
            get => _floorToFloorHeightM;
            set
            {
                double v = Math.Max(2.2, Math.Min(15.0, value));
                if (Math.Abs(_floorToFloorHeightM - v) < 1e-4) return;
                _floorToFloorHeightM = v;
                Notify(nameof(FloorToFloorHeightM));
            }
        }

        public double ComputedElevationM
        {
            get => _computedElevationM;
            set
            {
                if (Math.Abs(_computedElevationM - value) < 1e-4) return;
                _computedElevationM = value;
                Notify(nameof(ComputedElevationM));
            }
        }

        public double SlabThicknessMm
        {
            get => _slabThicknessMm;
            set { _slabThicknessMm = Math.Max(120.0, Math.Min(600.0, value)); Notify(nameof(SlabThicknessMm)); }
        }

        private void Notify(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public enum RoomDiffuserPreference
    {
        LinearSlot = 0,     // Multi-size Linear Slot Diffuser + Side Plenum Box
        Square60x60 = 1,    // 600x600 mm Square Ceiling Diffuser
        None = 2            // N/A (Wall Split or Unconditioned)
    }

    public enum BuildingRiserZoneKind
    {
        Auto = 0,           // Auto-cluster vertically (Left / Center / Right or Per-Floor)
        Left = 1,           // Pin room to Left Vertical Riser Shaft
        Center = 2,         // Pin room to Center Vertical Riser Shaft
        Right = 3,          // Pin room to Right Vertical Riser Shaft
        DedicatedFloor = 4  // Pin room to Dedicated Per-Floor AHU Riser
    }

    public enum FullProjectAhuStrategy
    {
        VerticalZoneRisers = 0,  // Cluster across floors (Left / Center / Right) capped by Max CFM/AHU (30k/40k/50k)
        DedicatedAhuPerFloor = 1 // One dedicated AHU on Roof per Floor (AHU-1 -> L1, AHU-2 -> L2, ...)
    }

    public enum WallRoleKind
    {
        InteriorPartition = 0,
        Exterior = 1,
        CorridorWall = 2,
        FireRated = 3
    }

    public enum ExitZoneKind
    {
        ProtectedStairEnclosure = 0,  // بئر سلم محمي (2-HR)
        ExitPassageway = 1,           // ممر خروج محمي
        ExitDischargeZone = 2,        // منطقة الخروج الخارجي (Exit Discharge)
        ExteriorEscapeFacade = 3      // واجهة الهروب ومخارج الواجهة
    }

    public struct MepPt2D
    {
        public double X { get; set; }
        public double Y { get; set; }

        public MepPt2D(double x, double y) { X = x; Y = y; }

        public double DistanceTo(MepPt2D other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    public struct MepPt3D
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }

        public MepPt3D(double x, double y, double z = 0.0) { X = x; Y = y; Z = z; }
        public MepPt2D To2D() => new MepPt2D(X, Y);

        public double DistanceTo(MepPt3D other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            double dz = Z - other.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }

    public class MepPolygon2D
    {
        public List<MepPt2D> Points { get; set; } = new List<MepPt2D>();
        public bool IsValid => Points != null && Points.Count >= 3;

        public void GetBounds(out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = double.MaxValue; minY = double.MaxValue;
            maxX = double.MinValue; maxY = double.MinValue;
            if (Points == null) return;
            foreach (var p in Points)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
        }

        public double ComputeAreaM2()
        {
            if (!IsValid) return 0.0;
            double sum = 0.0;
            int n = Points.Count;
            for (int i = 0; i < n; i++)
            {
                var a = Points[i];
                var b = Points[(i + 1) % n];
                sum += (a.X * b.Y) - (b.X * a.Y);
            }
            return Math.Abs(sum) * 0.5 / 1_000_000.0;
        }

        public MepPt2D GetCentroid()
        {
            if (Points == null || Points.Count == 0) return new MepPt2D(0, 0);
            return new MepPt2D(Points.Average(pt0 => pt0.X), Points.Average(pt0 => pt0.Y));
        }

        public bool ContainsPoint(MepPt2D pt)
        {
            if (!IsValid) return false;
            bool inside = false;
            int n = Points.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = Points[i].X, yi = Points[i].Y;
                double xj = Points[j].X, yj = Points[j].Y;
                double denom = (yj - yi) == 0.0 ? 1e-9 : (yj - yi);
                if (((yi > pt.Y) != (yj > pt.Y)) && (pt.X < (xj - xi) * (pt.Y - yi) / denom + xi))
                    inside = !inside;
            }
            return inside;
        }

        public double DistanceToEdgesMm(MepPt2D pt)
        {
            if (!IsValid) return double.MaxValue;
            double minD = double.MaxValue;
            int n = Points.Count;
            for (int i = 0; i < n; i++)
            {
                double d = PtToSegDist(pt, Points[i], Points[(i + 1) % n]);
                if (d < minD) minD = d;
            }
            return minD;
        }

        public double DetectDominantEdgeAngleRad()
        {
            if (!IsValid) return 0.0;
            var binW = new Dictionary<int, double>();
            var binSin = new Dictionary<int, double>();
            var binCos = new Dictionary<int, double>();
            int n = Points.Count;
            double qPi = Math.PI * 0.25;
            double hPi = Math.PI * 0.5;

            for (int i = 0; i < n; i++)
            {
                var a = Points[i];
                var b = Points[(i + 1) % n];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 10.0) continue;

                double ang = Math.Atan2(dy, dx);
                while (ang >= qPi) ang -= hPi;
                while (ang < -qPi) ang += hPi;

                int bin = (int)Math.Round((ang * 180.0 / Math.PI) * 2.0);
                if (!binW.ContainsKey(bin)) { binW[bin] = 0.0; binSin[bin] = 0.0; binCos[bin] = 0.0; }
                binW[bin] += len;
                binSin[bin] += len * Math.Sin(ang * 4.0);
                binCos[bin] += len * Math.Cos(ang * 4.0);
            }

            if (binW.Count == 0) return 0.0;
            int best = binW.OrderByDescending(kv => kv.Value).First().Key;
            double avg = Math.Atan2(binSin[best], binCos[best]) * 0.25;
            return Math.Abs(avg) < (0.6 * Math.PI / 180.0) ? 0.0 : avg;
        }

        private static double PtToSegDist(MepPt2D p, MepPt2D a, MepPt2D b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lsq = dx * dx + dy * dy;
            if (lsq < 1e-9) return p.DistanceTo(a);
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lsq));
            return p.DistanceTo(new MepPt2D(a.X + t * dx, a.Y + t * dy));
        }
    }

    /// <summary>
    /// مسقط دور مسحوب تلقائياً من مشروع Revit (Floor Plan + Level) — يتيح التعليم الفوري بدون زر مسح
    /// </summary>
    public class MepFloorPlanItem : INotifyPropertyChanged
    {
        private bool _isSelected;
        private int _roomsCount;
        private int _corridorsCount;
        private int _stairsCount;

        public long LevelElementId { get; set; }
        public long FloorPlanViewId { get; set; } = -1;
        public string FloorPlanName { get; set; } = "";
        public string LevelName { get; set; } = "";
        public double ElevationM { get; set; }
        public bool IsActivePlan { get; set; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public int RoomsCount
        {
            get => _roomsCount;
            set { _roomsCount = value; NotifySummary(); }
        }

        public int CorridorsCount
        {
            get => _corridorsCount;
            set { _corridorsCount = value; NotifySummary(); }
        }

        public int StairsCount
        {
            get => _stairsCount;
            set { _stairsCount = value; NotifySummary(); }
        }

        public string DisplayLabel =>
            string.IsNullOrEmpty(FloorPlanName) || string.Equals(FloorPlanName, LevelName, StringComparison.OrdinalIgnoreCase)
                ? $"{LevelName}  ({ElevationM:+0.00;-0.00;0.00} m)"
                : $"{FloorPlanName}  [{LevelName} | {ElevationM:+0.00;-0.00;0.00} m]";

        public string MiniBadge =>
            RoomsCount > 0 || StairsCount > 0
                ? $"R:{RoomsCount} | C:{CorridorsCount} | S:{StairsCount}"
                : "";

        private void NotifySummary()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MiniBadge)));
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public class MepRoomModel : INotifyPropertyChanged
    {
        private RoomActivityKind _activity = RoomActivityKind.General;
        private double _suggestedAch = 6.0;
        private double _suggestedTr = 2.0;
        private bool _useTrSizing = false;
        private int _ductedSplitUnitCount = 1;
        private bool _userEditedUnitCount = false;
        private SuppressionSystemKind _suppressionAgent = SuppressionSystemKind.WaterSprinklers;
        private double _customRoomHeightM = 3.0;
        private RoomHvacSystemKind _assignedHvacSystem = RoomHvacSystemKind.CentralAHU;
        private RoomDiffuserPreference _assignedDiffuserStyle = RoomDiffuserPreference.LinearSlot;
        private BuildingRiserZoneKind _assignedRiserZone = BuildingRiserZoneKind.Auto;
        private RoomFireProtectionKind _roomFireProtection = RoomFireProtectionKind.Sprinklers;

        public long SourceElementId { get; set; }
        public long LevelElementId { get; set; }
        public string RoomNumber { get; set; } = "";
        public string RoomName { get; set; } = "Room";

        public RoomActivityKind Activity
        {
            get => _activity;
            set
            {
                if (_activity == value) return;
                _activity = value;
                OnPropertyChanged(nameof(Activity));
                OnPropertyChanged(nameof(CalculatedCfm));
            }
        }

        public string LevelName { get; set; } = "";
        public double LevelElevationMm { get; set; }
        public double CeilingHeightMm { get; set; } = 3000.0;
        public bool HasDetectedCeiling { get; set; }
        public bool IsFromLink { get; set; }
        public string LinkName { get; set; } = "";
        public bool IsMepSpace { get; set; }

        public MepPolygon2D OuterBoundary { get; set; } = new MepPolygon2D();
        public List<MepPolygon2D> InnerLoops { get; set; } = new List<MepPolygon2D>();
        public List<long> BoundingWallIds { get; set; } = new List<long>();

        public double AreaM2 { get; set; }

        public double SuggestedAch
        {
            get => _suggestedAch;
            set
            {
                if (Math.Abs(_suggestedAch - value) < 1e-6) return;
                _suggestedAch = Math.Max(0.0, value);
                OnPropertyChanged(nameof(SuggestedAch));
                OnPropertyChanged(nameof(CalculatedCfm));
            }
        }

        public double SuggestedTr
        {
            get => _suggestedTr;
            set
            {
                if (Math.Abs(_suggestedTr - value) < 1e-6) return;
                _suggestedTr = Math.Max(0.0, value);
                OnPropertyChanged(nameof(SuggestedTr));
                OnPropertyChanged(nameof(CalculatedCfm));
                OnPropertyChanged(nameof(EstimatedDiffuserCount));
                if (!_userEditedUnitCount)
                {
                    _ductedSplitUnitCount = Math.Max(1, (int)Math.Ceiling(_suggestedTr / 10.0));
                    OnPropertyChanged(nameof(DuctedSplitUnitCount));
                }
            }
        }

        /// <summary>
        /// عدد الماكينات المقترح للغرفة (قابل للتعديل المباشر من المستخدم في جدول HVAC — مثلاً 35 TR يقترح 4 ماكينات ويسمح للمستخدم بتغييرها لـ 3 أو 2!)
        /// </summary>
        public int DuctedSplitUnitCount
        {
            get => Math.Max(1, _ductedSplitUnitCount);
            set
            {
                int v = Math.Max(1, Math.Min(20, value));
                _userEditedUnitCount = true;
                if (_ductedSplitUnitCount == v) return;
                _ductedSplitUnitCount = v;
                OnPropertyChanged(nameof(DuctedSplitUnitCount));
            }
        }

        public bool UserEditedUnitCount => _userEditedUnitCount;

        public void SetSuggestedUnitCountAuto(double maxTrPerUnit)
        {
            if (_userEditedUnitCount) return;
            double cap = Math.Max(2.0, maxTrPerUnit);
            int autoCnt = Math.Max(1, (int)Math.Ceiling(Math.Max(0.5, _suggestedTr) / cap));
            if (_ductedSplitUnitCount != autoCnt)
            {
                _ductedSplitUnitCount = autoCnt;
                OnPropertyChanged(nameof(DuctedSplitUnitCount));
            }
        }

        public bool UseTrSizing
        {
            get => _useTrSizing;
            set
            {
                if (_useTrSizing == value) return;
                _useTrSizing = value;
                OnPropertyChanged(nameof(UseTrSizing));
                OnPropertyChanged(nameof(CalculatedCfm));
            }
        }

        public double CalculatedCfm => UseTrSizing
            ? (SuggestedTr * 400.0)
            : ((AreaM2 * (CeilingHeightMm / 1000.0) * SuggestedAch / 3600.0) * 2118.88);

        public SuppressionSystemKind SuppressionAgent
        {
            get => _suppressionAgent;
            set
            {
                if (_suppressionAgent == value) return;
                _suppressionAgent = value;
                if (value == SuppressionSystemKind.CO2) _roomFireProtection = RoomFireProtectionKind.CO2;
                else if (value == SuppressionSystemKind.FM200) _roomFireProtection = RoomFireProtectionKind.FM200;
                else if (value == SuppressionSystemKind.Novec1230) _roomFireProtection = RoomFireProtectionKind.Novec1230;
                else if (_roomFireProtection != RoomFireProtectionKind.None) _roomFireProtection = RoomFireProtectionKind.Sprinklers;
                OnPropertyChanged(nameof(SuppressionAgent));
                OnPropertyChanged(nameof(IsCleanAgentRoom));
                OnPropertyChanged(nameof(RoomFireProtection));
                OnPropertyChanged(nameof(FireProtectionDisplay));
            }
        }

        public RoomFireProtectionKind RoomFireProtection
        {
            get => _roomFireProtection;
            set
            {
                if (_roomFireProtection == value) return;
                _roomFireProtection = value;
                if (value == RoomFireProtectionKind.CO2) _suppressionAgent = SuppressionSystemKind.CO2;
                else if (value == RoomFireProtectionKind.FM200) _suppressionAgent = SuppressionSystemKind.FM200;
                else if (value == RoomFireProtectionKind.Novec1230) _suppressionAgent = SuppressionSystemKind.Novec1230;
                else _suppressionAgent = SuppressionSystemKind.WaterSprinklers;
                OnPropertyChanged(nameof(RoomFireProtection));
                OnPropertyChanged(nameof(FireProtectionDisplay));
                OnPropertyChanged(nameof(SuppressionAgent));
                OnPropertyChanged(nameof(IsCleanAgentRoom));
            }
        }

        /// <summary>
        /// Displays the protection system label if required, or blank ("") when None!
        /// </summary>
        public string FireProtectionDisplay
        {
            get
            {
                switch (_roomFireProtection)
                {
                    case RoomFireProtectionKind.Sprinklers: return "Sprinklers (NFPA 13)";
                    case RoomFireProtectionKind.CO2: return "CO2 (NFPA 12)";
                    case RoomFireProtectionKind.FM200: return "FM-200 (NFPA 2001)";
                    case RoomFireProtectionKind.Novec1230: return "Novec 1230 (NFPA 2001)";
                    default: return "";
                }
            }
        }

        public double CustomRoomHeightM
        {
            get => _customRoomHeightM > 0.5 ? _customRoomHeightM : (CeilingHeightMm / 1000.0);
            set
            {
                double v = Math.Max(1.8, Math.Min(15.0, value));
                if (Math.Abs(_customRoomHeightM - v) < 1e-4) return;
                _customRoomHeightM = v;
                OnPropertyChanged(nameof(CustomRoomHeightM));
                OnPropertyChanged(nameof(RoomVolumeM3));
            }
        }

        public double RoomVolumeM3 => AreaM2 * CustomRoomHeightM;
        public bool IsCleanAgentRoom => SuppressionAgent != SuppressionSystemKind.WaterSprinklers;

        public string SuggestedDetectorCode { get; set; } = "SD";
        public int OccupantLoadCount { get; set; } = 1;
        public string DisplaySource => IsFromLink ? "Link" : (IsMepSpace ? "Space" : "Host");

        public RoomHvacSystemKind AssignedHvacSystem
        {
            get => _assignedHvacSystem;
            set
            {
                if (_assignedHvacSystem == value) return;
                _assignedHvacSystem = value;
                if (value == RoomHvacSystemKind.WallSplit || value == RoomHvacSystemKind.Unconditioned)
                    _assignedDiffuserStyle = RoomDiffuserPreference.None;
                else if (_assignedDiffuserStyle == RoomDiffuserPreference.None)
                    _assignedDiffuserStyle = RoomDiffuserPreference.LinearSlot;
                OnPropertyChanged(nameof(AssignedHvacSystem));
                OnPropertyChanged(nameof(AssignedDiffuserStyle));
                OnPropertyChanged(nameof(EstimatedDiffuserCount));
                OnPropertyChanged(nameof(CalculatedCfm));
            }
        }

        public RoomDiffuserPreference AssignedDiffuserStyle
        {
            get => _assignedDiffuserStyle;
            set
            {
                if (_assignedDiffuserStyle == value) return;
                _assignedDiffuserStyle = value;
                OnPropertyChanged(nameof(AssignedDiffuserStyle));
            }
        }

        public BuildingRiserZoneKind AssignedRiserZone
        {
            get => _assignedRiserZone;
            set
            {
                if (_assignedRiserZone == value) return;
                _assignedRiserZone = value;
                OnPropertyChanged(nameof(AssignedRiserZone));
            }
        }

        public int EstimatedDiffuserCount
        {
            get
            {
                if (_assignedHvacSystem == RoomHvacSystemKind.WallSplit || _assignedHvacSystem == RoomHvacSystemKind.Unconditioned)
                    return 0;
                double cfm = CalculatedCfm;
                if (cfm < 40.0) return 0;
                return Math.Max(1, (int)Math.Ceiling(cfm / 450.0));
            }
        }

        public void RefreshCalculatedCfm()
        {
            OnPropertyChanged(nameof(CalculatedCfm));
            OnPropertyChanged(nameof(EstimatedDiffuserCount));
        }

        private void OnPropertyChanged(string propName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public class MepWallModel
    {
        public long SourceElementId { get; set; }
        public long LevelElementId { get; set; }
        public string WallTypeName { get; set; } = "";
        public WallRoleKind Role { get; set; } = WallRoleKind.InteriorPartition;
        public double FireRatingHours { get; set; } = 0.0;
        public double ThicknessMm { get; set; } = 200.0;
        public MepPt2D StartMm { get; set; }
        public MepPt2D EndMm { get; set; }
        public double BaseElevationMm { get; set; }
        public double TopElevationMm { get; set; }
        public bool IsFromLink { get; set; }
        public double LengthMm => StartMm.DistanceTo(EndMm);
        public bool IsFireRated => FireRatingHours >= 0.5 || Role == WallRoleKind.FireRated;
        public bool IsExterior => Role == WallRoleKind.Exterior;
    }

    public class MepDoorModel
    {
        public long SourceElementId { get; set; }
        public long HostWallId { get; set; } = -1;
        public long LevelElementId { get; set; }
        public string LevelName { get; set; } = "";
        public string Mark { get; set; } = "";
        public string TypeName { get; set; } = "";
        public MepPt3D LocationMm { get; set; }
        public double WidthMm { get; set; } = 1000.0;
        public bool IsExterior { get; set; }
        public bool IsExitOrStairDoor { get; set; }
        public bool IsFromLink { get; set; }
    }

    public class MepColumnModel
    {
        public long SourceElementId { get; set; }
        public string TypeName { get; set; } = "";
        public MepPolygon2D Footprint { get; set; } = new MepPolygon2D();
        public double BaseElevationMm { get; set; }
        public double TopElevationMm { get; set; }
        public bool IsFromLink { get; set; }
    }

    public class MepStairModel
    {
        public long SourceElementId { get; set; }
        public string LevelName { get; set; } = "";
        public string Name { get; set; } = "Stair";
        public MepPt3D CenterMm { get; set; }
        public MepPolygon2D Footprint { get; set; } = new MepPolygon2D();
        public bool IsFromLink { get; set; }
    }

    public class MepCeilingModel
    {
        public long SourceElementId { get; set; }
        public MepPolygon2D Footprint { get; set; } = new MepPolygon2D();
        public double BottomElevationMm { get; set; }
        public bool IsFromLink { get; set; }
    }

    /// <summary>
    /// منطقة خروج أو واجهة هروب مكتشفة تلقائياً لمخطط السلامة المعمارية (Exit Zone / Escape Facade)
    /// </summary>
    public class MepExitZoneModel
    {
        public string ZoneName { get; set; } = "";
        public string LevelName { get; set; } = "";
        public ExitZoneKind Kind { get; set; }
        public MepPolygon2D ZoneBoundary { get; set; } = new MepPolygon2D();
        public MepPt2D EscapeDirectionUnit { get; set; } = new MepPt2D(1, 0);
        public double ClearExitWidthMm { get; set; }
    }

    public class ArchScanResult
    {
        public string ScannedFloorsSummary { get; set; } = "";
        public List<long> ScannedLevelIds { get; } = new List<long>();
        public int LinksScannedCount { get; set; }
        public DateTime ScannedAt { get; set; } = DateTime.Now;

        public List<MepRoomModel> Rooms { get; } = new List<MepRoomModel>();
        public List<MepWallModel> Walls { get; } = new List<MepWallModel>();
        public List<MepDoorModel> Doors { get; } = new List<MepDoorModel>();
        public List<MepColumnModel> Columns { get; } = new List<MepColumnModel>();
        public List<MepStairModel> Stairs { get; } = new List<MepStairModel>();
        public List<MepCeilingModel> Ceilings { get; } = new List<MepCeilingModel>();
        public List<MepExitZoneModel> ExitZones { get; } = new List<MepExitZoneModel>();

        public double TotalAreaM2 => Rooms.Sum(r0 => r0.AreaM2);
        public int CorridorCount => Rooms.Count(r0 => r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby);
        public int FireRatedWallsCount => Walls.Count(w0 => w0.IsFireRated);
        public int ExteriorFacadeWallsCount => Walls.Count(w0 => w0.IsExterior);
        public int ExitDoorsCount => Doors.Count(d0 => d0.IsExitOrStairDoor);
        public int EscapeFacadesCount => ExitZones.Count(z0 => z0.Kind == ExitZoneKind.ExteriorEscapeFacade || z0.Kind == ExitZoneKind.ExitDischargeZone);
    }
}
