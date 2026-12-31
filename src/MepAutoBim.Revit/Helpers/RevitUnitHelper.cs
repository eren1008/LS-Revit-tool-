using Autodesk.Revit.DB;
using MepAutoBim.Core.Models;

namespace MepAutoBim.Revit.Helpers
{
    public static class RevitUnitHelper
    {
        public static double MmToFeet(double mm)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
#else
            return UnitUtils.ConvertToInternalUnits(mm, DisplayUnitType.DUT_MILLIMETERS);
#endif
        }

        public static double FeetToMm(double feet)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
#else
            return UnitUtils.ConvertFromInternalUnits(feet, DisplayUnitType.DUT_MILLIMETERS);
#endif
        }

        public static double MetersToFeet(double meters)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertToInternalUnits(meters, UnitTypeId.Meters);
#else
            return UnitUtils.ConvertToInternalUnits(meters, DisplayUnitType.DUT_METERS);
#endif
        }

        public static double FeetToMeters(double feet)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
#else
            return UnitUtils.ConvertFromInternalUnits(feet, DisplayUnitType.DUT_METERS);
#endif
        }

        public static double SqFeetToSqMeters(double sqFeet)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertFromInternalUnits(sqFeet, UnitTypeId.SquareMeters);
#else
            return UnitUtils.ConvertFromInternalUnits(sqFeet, DisplayUnitType.DUT_SQUARE_METERS);
#endif
        }

        public static double CfmToInternalFlow(double cfm)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertToInternalUnits(cfm, UnitTypeId.CubicFeetPerMinute);
#else
            return UnitUtils.ConvertToInternalUnits(cfm, DisplayUnitType.DUT_CUBIC_FEET_PER_MINUTE);
#endif
        }

        public static double PascalsToInternalPressure(double pa)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertToInternalUnits(pa, UnitTypeId.Pascals);
#else
            return UnitUtils.ConvertToInternalUnits(pa, DisplayUnitType.DUT_PASCALS);
#endif
        }

        public static XYZ ToXyz(MepPt3D ptMm) => new XYZ(MmToFeet(ptMm.X), MmToFeet(ptMm.Y), MmToFeet(ptMm.Z));
        public static XYZ ToXyz(MepPt2D ptMm, double zMm = 0.0) => new XYZ(MmToFeet(ptMm.X), MmToFeet(ptMm.Y), MmToFeet(zMm));
        public static MepPt3D ToPt3DMm(XYZ xyz) => new MepPt3D(FeetToMm(xyz.X), FeetToMm(xyz.Y), FeetToMm(xyz.Z));
        public static MepPt2D ToPt2DMm(XYZ xyz) => new MepPt2D(FeetToMm(xyz.X), FeetToMm(xyz.Y));

        public static long GetIdValue(ElementId id)
        {
            if (id == null) return -1L;
#if REVIT2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        public static ElementId MakeId(long val)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(val);
#else
            return new ElementId((int)val);
#endif
        }
    }
}
