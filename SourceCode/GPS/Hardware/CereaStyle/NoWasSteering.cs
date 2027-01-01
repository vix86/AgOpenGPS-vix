using System;

namespace AgOpenGPS.Hardware.CereaStyle
{
    internal static class NoWasSteering
    {
        internal const double MinimumSpeedKmh = 3.6;
        private const double RadiansPerDegree = Math.PI / 180.0;

        internal static bool TryEstimateAngle(double speedKmh, double wheelbaseMetres,
            double yawRateDegreesPerSecond, out double angleDegrees)
        {
            angleDegrees = 0;
            if (!IsFinite(speedKmh) || speedKmh < MinimumSpeedKmh || !IsFinite(wheelbaseMetres)
                || wheelbaseMetres <= 0 || !IsFinite(yawRateDegreesPerSecond)) return false;

            double curvature = yawRateDegreesPerSecond * RadiansPerDegree / (speedKmh / 3.6);
            angleDegrees = Math.Atan(wheelbaseMetres * curvature) / RadiansPerDegree;
            return true;
        }

        internal static double RequiredYawRate(double speedKmh, double wheelbaseMetres, double angleDegrees)
        {
            return (speedKmh / 3.6) * Math.Tan(angleDegrees * RadiansPerDegree)
                / (wheelbaseMetres * RadiansPerDegree);
        }

        internal static double ComputeCommand(double errorDegrees, double deadbandDegrees,
            int gain, int minimumPwm, int lowPwm, int highPwm)
        {
            if (!IsFinite(errorDegrees) || !IsFinite(deadbandDegrees) || gain <= 0) return 0;
            double excessError = Math.Abs(errorDegrees) - Math.Max(0, deadbandDegrees);
            if (excessError <= 0) return 0;

            highPwm = Math.Max(0, Math.Min(255, highPwm));
            lowPwm = Math.Max(0, Math.Min(lowPwm, highPwm));
            minimumPwm = Math.Max(0, Math.Min(minimumPwm, highPwm));
            double cap = lowPwm + (highPwm - lowPwm) * Math.Min(1, excessError / 5.0);
            // Fade in the breakaway compensation over the first degree beyond the deadband.
            double pwm = Math.Min(cap, minimumPwm * Math.Min(1, excessError) + gain * excessError);
            return Math.Sign(errorDegrees) * pwm / 255.0;
        }

        internal static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
