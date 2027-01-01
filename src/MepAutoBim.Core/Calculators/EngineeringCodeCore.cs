using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MepAutoBim.Core.Models;

namespace MepAutoBim.Core.Calculators
{
    public enum FireHazardClass
    {
        LightHazard = 0,
        OrdinaryHazard = 1,
        ExtraHazard = 2
    }

    public class UniformGridLayout
    {
        public int Cols { get; set; }
        public int Rows { get; set; }
        public double ActualSxM { get; set; }
        public double ActualSyM { get; set; }
        public double DominantAngleRad { get; set; }
        public List<MepPt2D> Points { get; set; } = new List<MepPt2D>();
    }

    /// <summary>
    /// المحرك الحسابي الموحد للأكواد (NFPA 13 / 14 / 72 / 92 / 101 + SBC 201 / 501 / 801 + SMACNA + BS 5266)
    /// يشمل معادلات الرشاشات، FHC، التكييف SMACNA/ACH، مسار S-Pattern للإنذار، إنارة الطوارئ، والسلامة المعمارية
    /// </summary>

    public class CleanAgentDesignResult
    {
        public string RoomName { get; set; } = "";
        public string LevelName { get; set; } = "";
        public SuppressionSystemKind Agent { get; set; }
        public string AgentDisplayName { get; set; } = "";
        public string CodeStandard { get; set; } = "";
        public double AreaM2 { get; set; }
        public double HeightM { get; set; }
        public double VolumeM3 { get; set; }
        public double DesignConcentrationPct { get; set; }
        public double SpecificVolumeOrFactor { get; set; }
        public double TotalAgentWeightKg { get; set; }
        public double CylinderCapacityKg { get; set; }
        public double CylinderSizeLiters { get; set; }
        public int MainCylinderCount { get; set; }
        public int ReserveCylinderCount { get; set; }
        public int TotalCylinderCount => MainCylinderCount + ReserveCylinderCount;
        public int DischargeTimeSec { get; set; }
        public int NozzleCount { get; set; }
        public double NozzleMaxSpacingM { get; set; } = 6.1;
        public double SmokeSpacingM { get; set; } = 9.0;
        public double HeatSpacingM { get; set; } = 7.0;
        public double HeaderPipeDnMm { get; set; }
        public double BranchPipeDnMm { get; set; }
        public int SmokeDetectorCount { get; set; }
        public int HeatDetectorCount { get; set; }
        public string ReleasingPanelSpec { get; set; } = "";
        public string InstallationNotesAr { get; set; } = "";
    }

    public static class EngineeringCodeCore
    {
        public static RoomActivityKind ClassifyRoomActivity(string roomName)
        {
            string n = (roomName ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(n)) return RoomActivityKind.General;

            if (ContainsAny(n, "corridor", "hallway", "passage", "ممر", "طرقه", "طرقة")) return RoomActivityKind.Corridor;
            if (ContainsAny(n, "lobby", "foyer", "reception", "بهو", "استقبال")) return RoomActivityKind.Lobby;
            if (ContainsAny(n, "parking", "garage", "basement", "موقف", "مواقف", "قبو", "بدروم")) return RoomActivityKind.Parking;
            if (ContainsAny(n, "kitchen", "pantry", "بوفيه", "مطبخ")) return RoomActivityKind.Kitchen;
            if (ContainsAny(n, "toilet", "wc", "bath", "restroom", "lavatory", "حمام", "دورة مياه", "دورات")) return RoomActivityKind.Toilet;
            if (ContainsAny(n, "elec", "mech", "pump", "generator", "ahu", "riser", "chiller", "كهرباء", "ميكانيكا", "مضخات", "مولد")) return RoomActivityKind.ElectricalOrMech;
            if (ContainsAny(n, "store", "storage", "warehouse", "archive", "مستودع", "مخزن")) return RoomActivityKind.Storage;
            if (ContainsAny(n, "stair", "درج", "سلم")) return RoomActivityKind.StairEnclosure;
            if (ContainsAny(n, "restaurant", "dining", "cafe", "cafeteria", "coffee", "مطعم", "كافيه", "طعام")) return RoomActivityKind.Restaurant;
            if (ContainsAny(n, "bedroom", "master", "suite", "living", "apartment", "نوم", "ماستر", "معيشة", "غرفة نوم")) return RoomActivityKind.Bedroom;
            if (ContainsAny(n, "clinic", "exam", "dental", "doctor", "patient", "عيادة", "كشف", "أسنان")) return RoomActivityKind.Clinic;
            if (ContainsAny(n, "retail", "shop", "showroom", "hall", "meeting", "conference", "صالة", "معرض", "اجتماع")) return RoomActivityKind.RetailOrHall;
            if (ContainsAny(n, "office", "admin", "manager", "class", "مكتب", "إدارة", "فصل")) return RoomActivityKind.Office;

            return RoomActivityKind.General;
        }

        public static double GetSuggestedAch(RoomActivityKind kind)
        {
            switch (kind)
            {
                case RoomActivityKind.Parking: return 6.0;
                case RoomActivityKind.Kitchen: return 15.0;
                case RoomActivityKind.Toilet: return 12.0;
                case RoomActivityKind.ElectricalOrMech: return 8.0;
                case RoomActivityKind.Storage: return 4.0;
                case RoomActivityKind.Corridor: return 4.0;
                case RoomActivityKind.Lobby: return 6.0;
                case RoomActivityKind.RetailOrHall: return 8.0;
                case RoomActivityKind.StairEnclosure: return 0.0;
                case RoomActivityKind.Restaurant: return 10.0;
                case RoomActivityKind.Bedroom: return 5.0;
                case RoomActivityKind.Clinic: return 8.0;
                case RoomActivityKind.Office: return 6.0;
                default: return 6.0;
            }
        }

        /// <summary>
        /// معدل المساحة لكل طن تبريد (m²/TR) وفق ظروف الخليج/السعودية (ASHRAE / SBC 601) حسب نشاط الغرفة
        /// </summary>
        public static double GetCoolingAreaPerTrM2(RoomActivityKind kind)
        {
            switch (kind)
            {
                case RoomActivityKind.Kitchen: return 8.5;
                case RoomActivityKind.Restaurant: return 10.0;
                case RoomActivityKind.RetailOrHall: return 12.0;
                case RoomActivityKind.Lobby: return 14.0;
                case RoomActivityKind.Clinic: return 15.0;
                case RoomActivityKind.Office: return 16.0;
                case RoomActivityKind.Bedroom: return 18.0;
                case RoomActivityKind.Corridor: return 24.0;
                case RoomActivityKind.Storage: return 28.0;
                case RoomActivityKind.ElectricalOrMech: return 14.0;
                case RoomActivityKind.StairEnclosure:
                case RoomActivityKind.Toilet:
                case RoomActivityKind.Parking:
                    return 0.0;
                default: return 16.0;
            }
        }

        /// <summary>
        /// حساب الطن التبريدي (TR) تلقائياً حسب مساحة ونشاط الغرفة + معامل أمان 25% وتقريبه لأقرب سعة ماكينة قياسية
        /// (مثال: 2.0 TR → 800 CFM عند 400 CFM/TR)
        /// </summary>
        public static double ComputeSuggestedCoolingTr(RoomActivityKind kind, double areaM2, double safetyFactorPct = 25.0)
        {
            if (areaM2 < 2.0) return 0.0;
            double m2PerTr = GetCoolingAreaPerTrM2(kind);
            if (m2PerTr <= 0.1) return 0.0;

            double rawTr = (areaM2 / m2PerTr) * (1.0 + Math.Max(0.0, safetyFactorPct) / 100.0);
            double[] stdTons = { 1.0, 1.5, 2.0, 2.5, 3.0, 3.5, 4.0, 5.0, 6.0, 7.5, 10.0 };
            foreach (double st in stdTons)
            {
                if (rawTr <= st) return st;
            }
            return Math.Ceiling(rawTr * 2.0) / 2.0;
        }

        public static string GetSuggestedDetectorCode(RoomActivityKind kind)
        {
            switch (kind)
            {
                case RoomActivityKind.Parking: return "CO+HD";
                case RoomActivityKind.Kitchen: return "HD";
                case RoomActivityKind.ElectricalOrMech: return "MD";
                case RoomActivityKind.Toilet: return "NONE";
                default: return "SD";
            }
        }

        public static int ComputeOccupantLoad(RoomActivityKind kind, double areaM2)
        {
            if (areaM2 < 1.0) return 0;
            double factorM2PerPerson;
            switch (kind)
            {
                case RoomActivityKind.Office: factorM2PerPerson = 14.0; break;
                case RoomActivityKind.RetailOrHall: factorM2PerPerson = 5.6; break;
                case RoomActivityKind.Parking: factorM2PerPerson = 18.6; break;
                case RoomActivityKind.Storage: factorM2PerPerson = 27.9; break;
                case RoomActivityKind.ElectricalOrMech: factorM2PerPerson = 27.9; break;
                case RoomActivityKind.Kitchen: factorM2PerPerson = 18.6; break;
                case RoomActivityKind.Corridor:
                case RoomActivityKind.Toilet:
                case RoomActivityKind.StairEnclosure:
                    return 0;
                default: factorM2PerPerson = 9.3; break;
            }
            return Math.Max(1, (int)Math.Ceiling(areaM2 / factorM2PerPerson));
        }

        public static double ComputeRequiredExitWidthMm(int totalOccupants, bool isSprinklered)
        {
            double mmPerPerson = isSprinklered ? 3.8 : 5.1;
            return Math.Max(915.0, totalOccupants * mmPerPerson);
        }

        public static bool RequiresFhcPrv(int totalFloorsCount, double floorElevationFromTopM)
        {
            return totalFloorsCount >= 10 || floorElevationFromTopM >= 35.0;
        }

        public static double GetEmergencyLightMaxSpacingM(RoomActivityKind kind)
        {
            if (kind == RoomActivityKind.Corridor || kind == RoomActivityKind.Lobby) return 7.5;
            if (kind == RoomActivityKind.ElectricalOrMech || kind == RoomActivityKind.StairEnclosure) return 6.0;
            if (kind == RoomActivityKind.Parking) return 10.0;
            return 9.0;
        }

        public static double ParseFireRatingHours(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0.0;
            string s = text.ToLowerInvariant();
            if (s.Contains("3hr") || s.Contains("3-hr") || s.Contains("3 hr") || s.Contains("180")) return 3.0;
            if (s.Contains("2hr") || s.Contains("2-hr") || s.Contains("2 hr") || s.Contains("120") || s.Contains("ساعتين")) return 2.0;
            if (s.Contains("1.5") || s.Contains("90")) return 1.5;
            if (s.Contains("1hr") || s.Contains("1-hr") || s.Contains("1 hr") || s.Contains("60") || s.Contains("ساعة")) return 1.0;

            var m = Regex.Match(s, @"(\d+(\.\d+)?)\s*(h|hr|hour)");
            if (m.Success && double.TryParse(m.Groups[1].Value, out double hrs))
                return hrs;

            if (s.Contains("fire") || s.Contains("حريق")) return 1.0;
            return 0.0;
        }

        public static double GetFirePipeDnMm(int sprinklerCount)
        {
            if (sprinklerCount <= 2) return 25.0;
            if (sprinklerCount <= 4) return 32.0;
            if (sprinklerCount <= 5) return 40.0;
            if (sprinklerCount <= 10) return 50.0;
            if (sprinklerCount <= 20) return 65.0;
            if (sprinklerCount <= 40) return 80.0;
            if (sprinklerCount <= 100) return 100.0;
            return 150.0;
        }

        public static void GetSprinklerMaxSpacing(FireHazardClass hazard, out double maxSxM, out double maxSyM, out double maxAreaM2)
        {
            switch (hazard)
            {
                case FireHazardClass.LightHazard:
                    maxSxM = 4.6; maxSyM = 4.5; maxAreaM2 = 20.9; break;
                case FireHazardClass.ExtraHazard:
                    maxSxM = 3.0; maxSyM = 3.0; maxAreaM2 = 9.3; break;
                default:
                    maxSxM = 3.6; maxSyM = 3.3; maxAreaM2 = 12.1; break;
            }
        }

        public static void GetLifeSafetyLimitsM(bool isSprinklered, out double maxTravelM, out double maxCommonPathM, out double maxDeadEndM)
        {
            maxTravelM = isSprinklered ? 91.0 : 61.0;
            maxCommonPathM = isSprinklered ? 30.0 : 23.0;
            maxDeadEndM = isSprinklered ? 15.0 : 6.0;
        }

        /// <summary>
        /// تحجيم الصاج المستطيل وفق SMACNA / ASHRAE مع حساب السرعة والاحتكاك (Darcy-Weisbach Pa/m)
        /// </summary>
        public static void SizeRectangularDuct(
            double cfm,
            double maxVelMs,
            double maxWidthMm,
            double maxHeightMm,
            double maxAspectRatio,
            out double widthMm,
            out double heightMm,
            out double actualVelMs,
            out double frictionPaPerM)
        {
            double qM3s = Math.Max(0.05, cfm * 0.000471947);
            double reqAreaM2 = qM3s / Math.Max(1.0, maxVelMs);
            double safeAspect = Math.Max(1.5, Math.Min(5.0, maxAspectRatio));
            double effMaxW = Math.Max(300.0, Math.Min(maxWidthMm, maxHeightMm * safeAspect));

            double minDimMm = cfm <= 360.0 ? 150.0 : 200.0;
            double hMm = Math.Min(maxHeightMm, Math.Max(minDimMm, Math.Ceiling((Math.Sqrt(reqAreaM2 / 2.0) * 1000.0) / 50.0) * 50.0));
            double wMm = Math.Max(minDimMm, Math.Ceiling(((reqAreaM2 / (hMm / 1000.0)) * 1000.0) / 50.0) * 50.0);

            while ((wMm > hMm * safeAspect || wMm > effMaxW) && hMm < maxHeightMm)
            {
                hMm = Math.Min(maxHeightMm, hMm + 50.0);
                wMm = Math.Max(minDimMm, Math.Ceiling(((reqAreaM2 / (hMm / 1000.0)) * 1000.0) / 50.0) * 50.0);
            }

            wMm = Math.Min(effMaxW, wMm);
            if (wMm < hMm) { double tmp = wMm; wMm = hMm; hMm = tmp; }

            widthMm = wMm;
            heightMm = hMm;

            double a = wMm / 1000.0;
            double b = hMm / 1000.0;
            actualVelMs = qM3s / (a * b);

            double de = 1.30 * Math.Pow(a * b, 0.625) / Math.Pow(a + b, 0.25);
            double re = Math.Max(4000.0, (actualVelMs * de) / 1.5e-5);
            double eps = 0.00009;
            double logTerm = Math.Log10((eps / (3.7 * de)) + (5.74 / Math.Pow(re, 0.9)));
            double f = 0.25 / (logTerm * logTerm);
            frictionPaPerM = f * (1.0 / de) * (0.5 * 1.2 * actualVelMs * actualVelMs);
        }

        public static bool TryIntersectSegments2D(
            MepPt2D a, MepPt2D b, MepPt2D c, MepPt2D d, out MepPt2D hit)
        {
            hit = new MepPt2D(0, 0);
            double d1x = b.X - a.X, d1y = b.Y - a.Y;
            double d2x = d.X - c.X, d2y = d.Y - c.Y;
            double denom = d1x * d2y - d1y * d2x;
            if (Math.Abs(denom) < 1e-5) return false;

            double rx = c.X - a.X, ry = c.Y - a.Y;
            double t = (rx * d2y - ry * d2x) / denom;
            double u = (rx * d1y - ry * d1x) / denom;
            if (t > 0.02 && t < 0.98 && u > 0.01 && u < 0.99)
            {
                hit = new MepPt2D(a.X + t * d1x, a.Y + t * d1y);
                return true;
            }
            return false;
        }

        public static UniformGridLayout ComputeUniformAlignedGrid(
            MepPolygon2D roomPoly,
            double maxSxM,
            double maxSyM,
            List<MepPolygon2D> obstacles = null,
            double obstacleClearanceMm = 300.0)
        {
            var res = new UniformGridLayout();
            if (roomPoly == null || !roomPoly.IsValid) return res;

            double ang = roomPoly.DetectDominantEdgeAngleRad();
            res.DominantAngleRad = ang;

            var ctr = roomPoly.GetCentroid();
            double cm = Math.Cos(-ang), sm = Math.Sin(-ang);
            double cp = Math.Cos(ang), sp = Math.Sin(ang);

            var localPoly = new MepPolygon2D();
            foreach (var p in roomPoly.Points)
            {
                double dx = p.X - ctr.X, dy = p.Y - ctr.Y;
                localPoly.Points.Add(new MepPt2D(dx * cm - dy * sm, dx * sm + dy * cm));
            }

            localPoly.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
            double wMm = Math.Max(200.0, maxX - minX);
            double hMm = Math.Max(200.0, maxY - minY);

            int nx = Math.Max(1, (int)Math.Ceiling(wMm / Math.Max(500.0, maxSxM * 1000.0)));
            int ny = Math.Max(1, (int)Math.Ceiling(hMm / Math.Max(500.0, maxSyM * 1000.0)));
            double sxMm = wMm / nx;
            double syMm = hMm / ny;

            res.Cols = nx; res.Rows = ny;
            res.ActualSxM = sxMm / 1000.0; res.ActualSyM = syMm / 1000.0;

            for (int r = 0; r < ny; r++)
            {
                double ly = minY + (r + 0.5) * syMm;
                for (int c = 0; c < nx; c++)
                {
                    double lx = minX + (c + 0.5) * sxMm;
                    var lpt = new MepPt2D(lx, ly);
                    if (!localPoly.ContainsPoint(lpt)) continue;

                    var wpt = new MepPt2D(ctr.X + lx * cp - ly * sp, ctr.Y + lx * sp + ly * cp);
                    if (obstacles != null && IsBlocked(wpt, obstacles, obstacleClearanceMm))
                    {
                        if (TryNudge(wpt, roomPoly, obstacles, obstacleClearanceMm, out MepPt2D safe))
                            wpt = safe;
                        else
                            continue;
                    }
                    res.Points.Add(wpt);
                }
            }

            if (res.Points.Count == 0) res.Points.Add(ctr);
            return res;
        }

        /// <summary>
        /// ترتيب متعرّج منتظم (Serpentine S-Pattern) بدون أي التفاف حول كواشف الإنذار والـ CO
        /// </summary>
        public static List<int> BuildCleanSerpentineIndices(List<MepPt2D> pts, MepPt2D startRef, double stripTolMm = 1400.0)
        {
            var outIdx = new List<int>();
            if (pts == null || pts.Count == 0) return outIdx;
            if (pts.Count == 1) { outIdx.Add(0); return outIdx; }

            var items = new List<(int Idx, MepPt2D Pt)>(pts.Count);
            for (int i = 0; i < pts.Count; i++) items.Add((i, pts[i]));

            var sortedY = items.OrderBy(it0 => it0.Pt.Y).ToList();
            var strips = new List<List<(int Idx, MepPt2D Pt)>>();
            foreach (var it in sortedY)
            {
                if (strips.Count == 0 || Math.Abs(it.Pt.Y - strips[strips.Count - 1][0].Pt.Y) > stripTolMm)
                    strips.Add(new List<(int Idx, MepPt2D Pt)> { it });
                else
                    strips[strips.Count - 1].Add(it);
            }

            foreach (var st in strips)
                st.Sort((a0, b0) => a0.Pt.X.CompareTo(b0.Pt.X));

            // اختيار أقرب بداية صف لـ startRef
            double dTop = Math.Abs(strips[strips.Count - 1][0].Pt.Y - startRef.Y);
            double dBot = Math.Abs(strips[0][0].Pt.Y - startRef.Y);
            if (dTop < dBot) strips.Reverse();

            bool startRight = Math.Abs(strips[0][strips[0].Count - 1].Pt.X - startRef.X) <
                              Math.Abs(strips[0][0].Pt.X - startRef.X);

            for (int s = 0; s < strips.Count; s++)
            {
                bool rev = startRight ? (s % 2 == 0) : (s % 2 == 1);
                if (rev)
                {
                    for (int k = strips[s].Count - 1; k >= 0; k--) outIdx.Add(strips[s][k].Idx);
                }
                else
                {
                    for (int k = 0; k < strips[s].Count; k++) outIdx.Add(strips[s][k].Idx);
                }
            }
            return outIdx;
        }

        /// <summary>
        /// حساب أبعد نقطة داخل الغرفة بإزاحة معيارية 300 مم (1 ft) عن الجدران لوضع الشخص الواقف (SBC 201 / NFPA 101)
        /// </summary>
        public static MepPt2D FindMostRemotePointInRoom(
            MepRoomModel room, List<MepPt2D> exitPts, double wallOffsetMm = 300.0)
        {
            if (room == null || room.OuterBoundary == null || !room.OuterBoundary.IsValid)
                return new MepPt2D(0, 0);

            var poly = room.OuterBoundary;
            var ctr = poly.GetCentroid();
            if (exitPts == null || exitPts.Count == 0) return ctr;

            var candidates = new List<MepPt2D> { ctr };
            foreach (var v in poly.Points)
            {
                double dx = ctr.X - v.X;
                double dy = ctr.Y - v.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len <= wallOffsetMm * 1.2) continue;
                var cand = new MepPt2D(v.X + (dx / len) * wallOffsetMm, v.Y + (dy / len) * wallOffsetMm);
                if (poly.ContainsPoint(cand))
                    candidates.Add(cand);
            }

            MepPt2D bestPt = ctr;
            double bestMinDist = -1.0;
            foreach (var c in candidates)
            {
                double nearestExitDist = exitPts.Min(ex0 => ex0.DistanceTo(c));
                if (nearestExitDist > bestMinDist)
                {
                    bestMinDist = nearestExitDist;
                    bestPt = c;
                }
            }
            return bestPt;
        }

        /// <summary>
        /// فحص قاعدة تباعد المخارج (1/3 قطر المبنى مع الرشاشات، أو 1/2 قطر المبنى بدون رشاشات — SBC 201 Sec. 1007)
        /// </summary>
        public static bool CheckExitSeparationRule(
            List<MepRoomModel> floorRooms,
            List<MepPt2D> exitPts,
            bool isSprinklered,
            out double diagonalM,
            out double requiredSepM,
            out double actualMaxSepM)
        {
            diagonalM = 0.0; requiredSepM = 0.0; actualMaxSepM = 0.0;
            if (floorRooms == null || floorRooms.Count == 0 || exitPts == null || exitPts.Count < 2)
                return false;

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (var rm in floorRooms)
            {
                if (rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) continue;
                rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
                if (x1 < minX) minX = x1;
                if (y1 < minY) minY = y1;
                if (x2 > maxX) maxX = x2;
                if (y2 > maxY) maxY = y2;
            }

            diagonalM = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY)) / 1000.0;
            requiredSepM = diagonalM * (isSprinklered ? (1.0 / 3.0) : 0.5);

            for (int i = 0; i < exitPts.Count; i++)
            {
                for (int j = i + 1; j < exitPts.Count; j++)
                {
                    double dM = exitPts[i].DistanceTo(exitPts[j]) / 1000.0;
                    if (dM > actualMaxSepM) actualMaxSepM = dM;
                }
            }
            return actualMaxSepM >= requiredSepM;
        }

        /// <summary>
        /// تقسيم الحمل التبريدي لوحدات الاسبليت الجداري العادي بحد أقصى 3.0 طن لكل وحدة!
        /// إذا زاد الحمل عن 3 طن يوزعه تلقائياً على وحدتين أو أكثر (مثال: 4.5 طن → 2 وحدة × 2.5 طن)
        /// </summary>
        /// <summary>
        /// Standard ASHRAE Chilled Water Flow Rate: 2.4 GPM per Cooling Ton (10°F Delta-T, e.g. 44°F/54°F)
        /// </summary>
        public static double GetChilledWaterGpm(double coolingTons) => Math.Max(0.0, coolingTons) * 2.4;

        /// <summary>
        /// ASHRAE Chilled Water Pipe Sizing (Velocity <= 2.4 m/s, Head Loss <= 400 Pa/m) from DN25 to DN250
        /// </summary>
        public static double GetChilledWaterPipeDnMm(double gpm)
        {
            if (gpm <= 18.0) return 25.0;
            if (gpm <= 34.0) return 32.0;
            if (gpm <= 52.0) return 40.0;
            if (gpm <= 95.0) return 50.0;
            if (gpm <= 160.0) return 65.0;
            if (gpm <= 280.0) return 80.0;
            if (gpm <= 580.0) return 100.0;
            if (gpm <= 1050.0) return 125.0;
            if (gpm <= 1650.0) return 150.0;
            if (gpm <= 3200.0) return 200.0;
            return 250.0;
        }

        /// <summary>
        /// Sizes the Central Roof Chiller Plant (Active Chillers + Optional N+1 Standby Chiller)
        /// </summary>
        public static void SizeChillerPlant(
            double totalAhuCoolingTons,
            double maxTonsPerChiller,
            bool includeStandbyN1,
            out int activeChillers,
            out int standbyChillers,
            out double tonsPerChiller)
        {
            double cap = Math.Max(30.0, maxTonsPerChiller);
            double designTons = Math.Max(15.0, totalAhuCoolingTons * 1.10); // +10% plant piping & diversity margin
            activeChillers = Math.Max(1, (int)Math.Ceiling(designTons / cap));
            double rawEach = designTons / activeChillers;
            double[] stdChillers = { 30, 40, 50, 60, 75, 90, 100, 120, 150, 175, 200, 250, 300, 350, 400 };
            tonsPerChiller = Math.Ceiling(rawEach / 25.0) * 25.0;
            foreach (double st in stdChillers)
            {
                if (rawEach <= st) { tonsPerChiller = st; break; }
            }
            standbyChillers = includeStandbyN1 ? 1 : 0;
        }

        public static void SplitWallAcLoad(double totalTr, double maxTrPerUnit, out int unitCount, out double trPerUnit)
        {
            double cap = Math.Max(1.0, maxTrPerUnit);
            if (totalTr <= 0.1)
            {
                unitCount = 0;
                trPerUnit = 0.0;
                return;
            }

            unitCount = Math.Max(1, (int)Math.Ceiling(totalTr / cap));
            double rawEach = totalTr / unitCount;
            double[] stdSizes = { 1.0, 1.5, 2.0, 2.5, 3.0 };
            trPerUnit = 3.0;
            foreach (double sz in stdSizes)
            {
                if (rawEach <= sz + 0.05)
                {
                    trPerUnit = sz;
                    break;
                }
            }
            if (trPerUnit > cap) trPerUnit = cap;
        }

        /// <summary>
        /// الحساب الهندسي الكامل لأنظمة الإطفاء الغازية (CO2 / FM-200 / Novec 1230) وفق NFPA 12 و NFPA 2001 و SBC 801:
        /// يحسب الحجم، كمية الغاز (كجم)، عدد وحجم الأسطوانات، عدد النوزلات، أقطار المواسير، كواشف الـ Cross-Zone (دخان + حرارة)، ولوحة الإطفاء!
        /// </summary>
        public static CleanAgentDesignResult CalculateCleanAgentSuppression(
            string roomName,
            string levelName,
            SuppressionSystemKind agent,
            double areaM2,
            double heightM,
            double ambientTempC = 22.0,
            bool includeReserveBank = false,
            bool co2DeepSeated50Pct = false,
            double overrideNozzleSpacingM = 0.0)
        {
            double effArea = Math.Max(2.0, areaM2);
            double effHeight = Math.Max(2.0, heightM);
            double vol = effArea * effHeight;

            var res = new CleanAgentDesignResult
            {
                RoomName = roomName ?? "Room",
                LevelName = levelName ?? "",
                Agent = agent,
                AreaM2 = effArea,
                HeightM = effHeight,
                VolumeM3 = vol,
                SmokeSpacingM = 9.0, // NFPA 72 Smoke Detector standard max spacing (~30 ft = 9.0 m)
                HeatSpacingM = 7.0   // NFPA 72 Heat Detector standard max spacing (~23 ft = 7.0 m)
            };

            if (agent == SuppressionSystemKind.CO2)
            {
                res.CodeStandard = "NFPA 12 / SBC 801";
                if (co2DeepSeated50Pct)
                {
                    // NFPA 12 Table 5.4.2.1 — Deep-Seated Electrical / Cable Vaults (50% = 1.33 kg/m³)
                    res.AgentDisplayName = "CO2 Total Flooding (50% Deep-Seated)";
                    res.DesignConcentrationPct = 50.0;
                    res.SpecificVolumeOrFactor = 1.33;
                }
                else
                {
                    // NFPA 12 Table 5.3.2.2 — Surface Fire / Standard Electrical Switchgear Rooms (34%)
                    res.AgentDisplayName = "CO2 Total Flooding (34% Electrical Surface)";
                    res.DesignConcentrationPct = 34.0;
                    if (vol <= 4.0) res.SpecificVolumeOrFactor = 1.15;
                    else if (vol <= 14.0) res.SpecificVolumeOrFactor = 1.07;
                    else if (vol <= 45.0) res.SpecificVolumeOrFactor = 1.00;
                    else if (vol <= 126.0) res.SpecificVolumeOrFactor = 0.90;
                    else res.SpecificVolumeOrFactor = 0.80;
                }

                res.TotalAgentWeightKg = Math.Ceiling(vol * res.SpecificVolumeOrFactor);
                // اختيار سعة الأسطوانة القياسية (45 كجم/67.5 لتر، أو 60 كجم/80 لتر للكميات الكبيرة > 225 كجم لتقليل عدد الأسطوانات!)
                if (res.TotalAgentWeightKg > 225.0)
                {
                    res.CylinderCapacityKg = 60.0;
                    res.CylinderSizeLiters = 80.0;
                }
                else
                {
                    res.CylinderCapacityKg = 45.0;
                    res.CylinderSizeLiters = 67.5;
                }

                res.MainCylinderCount = Math.Max(1, (int)Math.Ceiling(res.TotalAgentWeightKg / res.CylinderCapacityKg));
                res.DischargeTimeSec = 60;
                // NFPA 12 360° Ceiling Nozzle listing: 6.1m × 6.1m (20ft × 20ft = 400 ft² / 37.2 m²), قابل للتعديل (مثلاً 3.05m = 100 ft²)
                res.NozzleMaxSpacingM = overrideNozzleSpacingM >= 2.0 ? overrideNozzleSpacingM : 6.1;
                double nzlAreaM2 = res.NozzleMaxSpacingM * res.NozzleMaxSpacingM;
                res.NozzleCount = Math.Max(1, (int)Math.Ceiling(effArea / nzlAreaM2));
                res.HeaderPipeDnMm = res.MainCylinderCount >= 4 ? 50.0 : (res.MainCylinderCount >= 2 ? 40.0 : 25.0);
                res.BranchPipeDnMm = 25.0;
                res.ReleasingPanelSpec = "CO2 Gas Releasing Panel (Cross-Zone) + 30s Pre-Discharge Delay + Lock-Off Valve (Outside Door)";
                res.InstallationNotesAr =
                    $"Install cylinder bank outside the room door on a common manifold with check valves, odorizer, and lock-off valve. " +
                    $"Use seamless Schedule 80 steel piping (ASTM A106 Gr.B) with 360° CO2 ceiling nozzles spaced at max {res.NozzleMaxSpacingM:0.1} m ({res.NozzleMaxSpacingM * res.NozzleMaxSpacingM * 10.764:0} ft²/nozzle per NFPA 12). " +
                    $"Provide staggered Cross-Zone detection (Smoke @ 9.0 m + Heat @ 7.0 m per NFPA 72) with Gas Releasing Panel, Manual Release/Abort switches, and Warning Horn/Strobe outside the door.";
            }
            else if (agent == SuppressionSystemKind.FM200)
            {
                res.AgentDisplayName = "FM-200 (HFC-227ea) Clean Agent";
                res.CodeStandard = "NFPA 2001 / SBC 801";
                res.DesignConcentrationPct = 7.5;
                double sFactor = 0.1269 + (0.000513 * ambientTempC);
                res.SpecificVolumeOrFactor = sFactor;
                double rawW = (vol / sFactor) * (res.DesignConcentrationPct / (100.0 - res.DesignConcentrationPct));
                res.TotalAgentWeightKg = Math.Ceiling(rawW * 1.05);

                if (res.TotalAgentWeightKg <= 50.0) { res.CylinderSizeLiters = 52.0; res.CylinderCapacityKg = 50.0; }
                else if (res.TotalAgentWeightKg <= 80.0) { res.CylinderSizeLiters = 80.0; res.CylinderCapacityKg = 80.0; }
                else if (res.TotalAgentWeightKg <= 105.0) { res.CylinderSizeLiters = 106.0; res.CylinderCapacityKg = 105.0; }
                else { res.CylinderSizeLiters = 140.0; res.CylinderCapacityKg = 140.0; }

                res.MainCylinderCount = Math.Max(1, (int)Math.Ceiling(res.TotalAgentWeightKg / res.CylinderCapacityKg));
                res.DischargeTimeSec = 10;
                // NFPA 2001 360° Ceiling Nozzle max spacing: 9.1m × 9.1m (30ft × 30ft = 900 ft² / 83.6 m²)
                res.NozzleMaxSpacingM = overrideNozzleSpacingM >= 2.0 ? overrideNozzleSpacingM : 9.1;
                res.NozzleCount = Math.Max(1, (int)Math.Ceiling(effArea / (res.NozzleMaxSpacingM * res.NozzleMaxSpacingM)));
                res.HeaderPipeDnMm = res.TotalAgentWeightKg > 150.0 ? 65.0 : (res.TotalAgentWeightKg > 70.0 ? 50.0 : 40.0);
                res.BranchPipeDnMm = res.NozzleCount > 1 ? 32.0 : 25.0;
                res.ReleasingPanelSpec = "FM-200 Addressable Releasing Panel (Cross-Zone) + 30s Countdown + Solenoid Actuator (Outside Door)";
                res.InstallationNotesAr =
                    $"Install FM-200 cylinder bank, Releasing Control Panel, and Manual Release/Abort switches outside the room door. " +
                    $"Use seamless Schedule 40/80 piping with 3000# fittings and 360° FM-200 nozzles spaced at max {res.NozzleMaxSpacingM:0.1} m (30x30 ft per NFPA 2001). " +
                    $"Provide staggered Cross-Zone detection (Smoke @ 9.0 m + Heat @ 7.0 m per NFPA 72), Door Fan Room Integrity Test, HVAC FSD shutdown interlock, and Pressure Relief Damper.";
            }
            else // Novec 1230 (FK-5-1-12)
            {
                res.AgentDisplayName = "Novec 1230 (FK-5-1-12) Clean Agent";
                res.CodeStandard = "NFPA 2001 / SBC 801";
                res.DesignConcentrationPct = 5.0;
                double sFactor = 0.0664 + (0.000274 * ambientTempC);
                res.SpecificVolumeOrFactor = sFactor;
                double rawW = (vol / sFactor) * (res.DesignConcentrationPct / (100.0 - res.DesignConcentrationPct));
                res.TotalAgentWeightKg = Math.Ceiling(rawW * 1.05);

                if (res.TotalAgentWeightKg <= 55.0) { res.CylinderSizeLiters = 52.0; res.CylinderCapacityKg = 55.0; }
                else if (res.TotalAgentWeightKg <= 88.0) { res.CylinderSizeLiters = 80.0; res.CylinderCapacityKg = 88.0; }
                else if (res.TotalAgentWeightKg <= 115.0) { res.CylinderSizeLiters = 106.0; res.CylinderCapacityKg = 115.0; }
                else { res.CylinderSizeLiters = 140.0; res.CylinderCapacityKg = 150.0; }

                res.MainCylinderCount = Math.Max(1, (int)Math.Ceiling(res.TotalAgentWeightKg / res.CylinderCapacityKg));
                res.DischargeTimeSec = 10;
                res.NozzleMaxSpacingM = overrideNozzleSpacingM >= 2.0 ? overrideNozzleSpacingM : 9.1;
                res.NozzleCount = Math.Max(1, (int)Math.Ceiling(effArea / (res.NozzleMaxSpacingM * res.NozzleMaxSpacingM)));
                res.HeaderPipeDnMm = res.TotalAgentWeightKg > 160.0 ? 65.0 : (res.TotalAgentWeightKg > 75.0 ? 50.0 : 40.0);
                res.BranchPipeDnMm = res.NozzleCount > 1 ? 32.0 : 25.0;
                res.ReleasingPanelSpec = "Novec 1230 Releasing Control Panel (Cross-Zone) + 30s Delay + Solenoid Actuator (Outside Door)";
                res.InstallationNotesAr =
                    $"Install Novec 1230 cylinders and Releasing Control Panel outside the room door. " +
                    $"Use seamless Schedule 40/80 steel piping with 360° discharge nozzles spaced at max {res.NozzleMaxSpacingM:0.1} m for full discharge within 10 seconds (NFPA 2001). " +
                    $"Provide staggered Cross-Zone detection (Smoke @ 9.0 m + Heat @ 7.0 m per NFPA 72), HVAC FSD shutdown interlock, Door Fan Test, and Pressure Relief Vent.";
            }

            res.ReserveCylinderCount = includeReserveBank ? res.MainCylinderCount : 0;
            // NFPA 72: Smoke = 9m×9m (81 m²), Heat = 7m×7m (49 m²) — بحد أدنى 1-2 للغرف الصغيرة حسب المساحة
            res.SmokeDetectorCount = Math.Max(1, (int)Math.Ceiling(effArea / (res.SmokeSpacingM * res.SmokeSpacingM)));
            res.HeatDetectorCount = Math.Max(1, (int)Math.Ceiling(effArea / (res.HeatSpacingM * res.HeatSpacingM)));
            return res;
        }

        /// <summary>
        /// يضمن بقاء نقطة وضع الماكينة أو الصاج داخل الحدود الحقيقية للغرفة (بما في ذلك الغرف المشطوفة/المائلة!)
        /// مع خلوص آمن عن جميع الجدران (minWallClearanceMm) — يمنع تماماً خروج الماكينة خارج الشطفة!
        /// </summary>
        public static MepPt2D FindSafeInteriorPointInPolygon(
            MepPolygon2D poly, MepPt2D preferredPt, double minWallClearanceMm = 650.0)
        {
            if (poly == null || !poly.IsValid) return preferredPt;

            if (poly.ContainsPoint(preferredPt) && poly.DistanceToEdgesMm(preferredPt) >= minWallClearanceMm)
                return preferredPt;

            // 1) محاولة سحب النقطة تدريجياً نحو مركز الغرفة حتى تدخل بالكامل بالخلوص المطلوب
            MepPt2D ctr = ComputeTrueInteriorCenter(poly);
            for (int step = 1; step <= 12; step++)
            {
                double t = step / 12.0;
                var cand = new MepPt2D(
                    preferredPt.X + (ctr.X - preferredPt.X) * t,
                    preferredPt.Y + (ctr.Y - preferredPt.Y) * t);
                if (poly.ContainsPoint(cand) && poly.DistanceToEdgesMm(cand) >= minWallClearanceMm)
                    return cand;
            }

            // 2) مسح شبكي سريع داخل حدود المضلع لإيجاد أقرب نقطة داخلية صالحة للهدف مع تخفيض تدريجي للخلوص إذا كانت الغرفة ضيقة
            poly.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
            double[] clearances = { minWallClearanceMm, minWallClearanceMm * 0.65, 280.0, 120.0 };
            int nx = 14, ny = 14;

            foreach (double clr in clearances)
            {
                bool found = false;
                MepPt2D best = ctr;
                double bestDist = double.MaxValue;
                for (int ix = 1; ix < nx; ix++)
                {
                    double x = minX + (maxX - minX) * (ix / (double)nx);
                    for (int iy = 1; iy < ny; iy++)
                    {
                        double y = minY + (maxY - minY) * (iy / (double)ny);
                        var c = new MepPt2D(x, y);
                        if (!poly.ContainsPoint(c)) continue;
                        if (poly.DistanceToEdgesMm(c) < clr) continue;
                        double d = c.DistanceTo(preferredPt);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = c;
                            found = true;
                        }
                    }
                }
                if (found) return best;
            }

            return ctr;
        }

        public static MepPt2D ComputeTrueInteriorCenter(MepPolygon2D poly)
        {
            if (poly == null || !poly.IsValid) return new MepPt2D(0, 0);
            MepPt2D avg = poly.GetCentroid();
            if (poly.ContainsPoint(avg)) return avg;

            poly.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
            MepPt2D best = avg;
            double bestEdgeD = -1.0;
            for (int ix = 1; ix < 12; ix++)
            {
                double x = minX + (maxX - minX) * (ix / 12.0);
                for (int iy = 1; iy < 12; iy++)
                {
                    double y = minY + (maxY - minY) * (iy / 12.0);
                    var c = new MepPt2D(x, y);
                    if (!poly.ContainsPoint(c)) continue;
                    double ed = poly.DistanceToEdgesMm(c);
                    if (ed > bestEdgeD) { bestEdgeD = ed; best = c; }
                }
            }
            return best;
        }

        /// <summary>
        /// يوزّع جريلات الطرقة في سنتر الطرقة بدقة (صف واحد متمركز بين جدارَي الطرقة عند كل نقطة، حتى لو كانت الطرقة بها شطفة!)
        /// </summary>
        public static UniformGridLayout ComputeCorridorCenterlinePoints(
            MepPolygon2D corridorPoly,
            int targetCount,
            double maxSpacingM,
            List<MepPolygon2D> obstacles = null,
            double obstacleClearanceMm = 300.0)
        {
            var res = new UniformGridLayout();
            if (corridorPoly == null || !corridorPoly.IsValid) return res;

            corridorPoly.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
            double w = Math.Max(200.0, maxX - minX);
            double h = Math.Max(200.0, maxY - minY);
            bool horiz = w >= h;
            res.DominantAngleRad = horiz ? 0.0 : (Math.PI * 0.5);

            double mainLenMm = horiz ? w : h;
            double maxSpMm = Math.Max(1500.0, maxSpacingM * 1000.0);
            int n = Math.Max(Math.Max(1, targetCount), (int)Math.Ceiling(mainLenMm / maxSpMm));

            res.Cols = horiz ? n : 1;
            res.Rows = horiz ? 1 : n;
            res.ActualSxM = (mainLenMm / n) / 1000.0;
            res.ActualSyM = (horiz ? h : w) / 1000.0;

            for (int i = 0; i < n; i++)
            {
                double frac = (i + 0.5) / n;
                MepPt2D pt;

                if (horiz)
                {
                    double x = minX + w * frac;
                    if (TryFindPolygonSpanAtX(corridorPoly, x, out double yLow, out double yHigh))
                        pt = new MepPt2D(x, (yLow + yHigh) * 0.5);
                    else
                        pt = new MepPt2D(x, (minY + maxY) * 0.5);
                }
                else
                {
                    double y = minY + h * frac;
                    if (TryFindPolygonSpanAtY(corridorPoly, y, out double xLow, out double xHigh))
                        pt = new MepPt2D((xLow + xHigh) * 0.5, y);
                    else
                        pt = new MepPt2D((minX + maxX) * 0.5, y);
                }

                if (!corridorPoly.ContainsPoint(pt))
                    pt = FindSafeInteriorPointInPolygon(corridorPoly, pt, 250.0);

                if (obstacles != null && IsBlocked(pt, obstacles, obstacleClearanceMm))
                {
                    if (TryNudge(pt, corridorPoly, obstacles, obstacleClearanceMm, out MepPt2D safe))
                        pt = safe;
                }
                res.Points.Add(pt);
            }

            if (res.Points.Count == 0) res.Points.Add(ComputeTrueInteriorCenter(corridorPoly));
            return res;
        }

        private static bool TryFindPolygonSpanAtX(MepPolygon2D poly, double x, out double yMin, out double yMax)
        {
            yMin = double.MaxValue;
            yMax = double.MinValue;
            var ys = new List<double>();
            int n = poly.Points.Count;
            for (int i = 0; i < n; i++)
            {
                var a = poly.Points[i];
                var b = poly.Points[(i + 1) % n];
                if ((a.X <= x && b.X >= x) || (b.X <= x && a.X >= x))
                {
                    double dx = b.X - a.X;
                    if (Math.Abs(dx) < 1e-6) continue;
                    double t = (x - a.X) / dx;
                    if (t >= 0.0 && t <= 1.0)
                        ys.Add(a.Y + t * (b.Y - a.Y));
                }
            }
            if (ys.Count < 2) return false;
            ys.Sort();
            // أخذ أوسع مقطع متصل داخل الطرقة عند الإحداثي X
            double bestSpan = -1.0;
            for (int k = 0; k + 1 < ys.Count; k += 2)
            {
                double sp = ys[k + 1] - ys[k];
                if (sp > bestSpan) { bestSpan = sp; yMin = ys[k]; yMax = ys[k + 1]; }
            }
            return bestSpan > 100.0;
        }

        private static bool TryFindPolygonSpanAtY(MepPolygon2D poly, double y, out double xMin, out double xMax)
        {
            xMin = double.MaxValue;
            xMax = double.MinValue;
            var xs = new List<double>();
            int n = poly.Points.Count;
            for (int i = 0; i < n; i++)
            {
                var a = poly.Points[i];
                var b = poly.Points[(i + 1) % n];
                if ((a.Y <= y && b.Y >= y) || (b.Y <= y && a.Y >= y))
                {
                    double dy = b.Y - a.Y;
                    if (Math.Abs(dy) < 1e-6) continue;
                    double t = (y - a.Y) / dy;
                    if (t >= 0.0 && t <= 1.0)
                        xs.Add(a.X + t * (b.X - a.X));
                }
            }
            if (xs.Count < 2) return false;
            xs.Sort();
            double bestSpan = -1.0;
            for (int k = 0; k + 1 < xs.Count; k += 2)
            {
                double sp = xs[k + 1] - xs[k];
                if (sp > bestSpan) { bestSpan = sp; xMin = xs[k]; xMax = xs[k + 1]; }
            }
            return bestSpan > 100.0;
        }

        private static bool IsBlocked(MepPt2D pt, List<MepPolygon2D> obstacles, double clrMm)
        {
            foreach (var obs in obstacles)
            {
                if (obs != null && obs.IsValid && (obs.ContainsPoint(pt) || obs.DistanceToEdgesMm(pt) < clrMm))
                    return true;
            }
            return false;
        }

        private static bool TryNudge(MepPt2D pt, MepPolygon2D roomPoly, List<MepPolygon2D> obstacles, double clrMm, out MepPt2D safePt)
        {
            safePt = pt;
            double step = Math.Max(350.0, clrMm * 1.4);
            MepPt2D[] offsets =
            {
                new MepPt2D(pt.X + step, pt.Y), new MepPt2D(pt.X - step, pt.Y),
                new MepPt2D(pt.X, pt.Y + step), new MepPt2D(pt.X, pt.Y - step),
                new MepPt2D(pt.X + step, pt.Y + step), new MepPt2D(pt.X - step, pt.Y + step),
                new MepPt2D(pt.X + step, pt.Y - step), new MepPt2D(pt.X - step, pt.Y - step)
            };
            foreach (var cand in offsets)
            {
                if (roomPoly.ContainsPoint(cand) && !IsBlocked(cand, obstacles, clrMm))
                {
                    safePt = cand;
                    return true;
                }
            }
            return false;
        }

        private static bool ContainsAny(string text, params string[] keys)
        {
            foreach (string k in keys)
                if (text.Contains(k)) return true;
            return false;
        }
    }
}
