using System;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Revit accepts a reference that is not square to the dimension, but then shows a wrong value.
    /// The tolerance is 0.2 degrees: the error stays near 0.1 mm on 10 m.</summary>
    public static class DimensionRules
    {
        private const double Tolerance = 0.0035;

        /// <param name="cosine">Dot product of the unit face normal and the unit dimension direction.</param>
        public static bool FaceIsSquare(double cosine) => Math.Abs(cosine) >= Math.Sqrt(1 - Tolerance * Tolerance);

        /// <param name="cosine">Dot product of the unit line direction and the unit dimension direction.</param>
        public static bool LineIsSquare(double cosine) => Math.Abs(cosine) <= Tolerance;
    }
}
