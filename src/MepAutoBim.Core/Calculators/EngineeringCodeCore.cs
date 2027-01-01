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
