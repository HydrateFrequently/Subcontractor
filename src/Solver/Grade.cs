using System;
using System.Linq;

namespace RampSolver
{
    /// <summary>
    /// The land as it is shaped for the interchange: hills cut and hollows filled, so gently that roads can follow it. The least smoothing that does is
    /// taken. Near highways that are there it lies at their height.
    /// </summary>
    public sealed class Grade
    {
        private const double kCell = 40, kReach = 1600, kNear = 700;
        private const int kHalf = (int)(kReach / kCell), kSize = 2 * kHalf + 1;
        private readonly double[,] m_Y;

        /// <summary>slope: what the land should not exceed near the middle.</summary>
        public Grade(Site site, double slope)
        {
            var y = new double[kSize, kSize]; var w = new double[kSize, kSize]; bool level = true;
            for (int i = 0; i < kSize; i++) for (int k = 0; k < kSize; k++) { y[i, k] = site.land(new V((i - kHalf) * kCell, (k - kHalf) * kCell)); w[i, k] = Far(i, k) > 900 ? 0.1 : 1; if (Math.Abs(y[i, k] - y[0, 0]) > 0.01) level = false; }
            foreach (var h in new[] { site.a, site.b }) if (h != null && h.stays && h.middle.y != null)
                for (int n = 0; n < h.middle.Count; n++)
                {
                    int i = (int)Math.Round(h.middle.p[n].x / kCell) + kHalf, k = (int)Math.Round(h.middle.p[n].z / kCell) + kHalf; if (i < 0 || k < 0 || i >= kSize || k >= kSize) continue;
                    if (Math.Abs(h.middle.y[n] - y[i, k]) > 0.01) level = false; y[i, k] = h.middle.y[n]; w[i, k] = 12;
                }
            m_Y = y; if (level) return;
            foreach (double wide in new[] { 60.0, 90, 130, 180, 240, 320, 420, 560, 750 }) { m_Y = Smooth(y, w, wide); if (Steepest() <= slope) break; }
        }

        private static double Far(int i, int k) => Math.Sqrt((i - kHalf) * (i - kHalf) + (k - kHalf) * (k - kHalf)) * kCell;

        private double Steepest()
        {
            double most = 0; int n = (int)(kNear / kCell);
            for (int i = kHalf - n; i < kHalf + n; i++) for (int k = kHalf - n; k < kHalf + n; k++) { if (Far(i, k) > kNear) continue; double a = m_Y[i + 1, k] - m_Y[i, k], b = m_Y[i, k + 1] - m_Y[i, k]; most = Math.Max(most, Math.Sqrt(a * a + b * b) / kCell); }
            return most;
        }

        private static double[,] Smooth(double[,] y, double[,] w, double wide)
        {
            int r = (int)Math.Ceiling(wide * 2.5 / kCell); var f = Enumerable.Range(0, r + 1).Select(i => Math.Exp(-i * kCell * i * kCell / (2 * wide * wide))).ToArray();
            double[,] a = new double[kSize, kSize], b = new double[kSize, kSize], c = new double[kSize, kSize];
            for (int i = 0; i < kSize; i++) for (int k = 0; k < kSize; k++) { double s = 0, t = 0; for (int j = Math.Max(0, i - r); j <= Math.Min(kSize - 1, i + r); j++) { double g = f[Math.Abs(j - i)] * w[j, k]; s += g * y[j, k]; t += g; } a[i, k] = s; b[i, k] = t; }
            for (int i = 0; i < kSize; i++) for (int k = 0; k < kSize; k++) { double s = 0, t = 0; for (int j = Math.Max(0, k - r); j <= Math.Min(kSize - 1, k + r); j++) { double g = f[Math.Abs(j - k)]; s += g * a[i, j]; t += g * b[i, j]; } c[i, k] = s / t; }
            return c;
        }

        public double At(V v)
        {
            double x = Math.Max(0, Math.Min(kSize - 1.000001, v.x / kCell + kHalf)), z = Math.Max(0, Math.Min(kSize - 1.000001, v.z / kCell + kHalf)); int i = (int)x, k = (int)z; x -= i; z -= k;
            return (m_Y[i, k] * (1 - x) + m_Y[i + 1, k] * x) * (1 - z) + (m_Y[i, k + 1] * (1 - x) + m_Y[i + 1, k + 1] * x) * z;
        }
    }
}
