using System;

namespace AgOpenGPS.Hardware.CereaStyle
{
    internal readonly struct NoWasGyroSample
    {
        internal double TimeSeconds { get; }
        internal double YawRate { get; }
        internal double AngularSpeed { get; }
        internal double LinearAcceleration { get; }

        internal NoWasGyroSample(double timeSeconds, double yawRate, double angularSpeed, double linearAcceleration)
        {
            TimeSeconds = timeSeconds;
            YawRate = yawRate;
            AngularSpeed = angularSpeed;
            LinearAcceleration = linearAcceleration;
        }
    }

    internal static class NoWasYawProjection
    {
        internal const int AutomaticAxis = 3;

        // IMU Brick 2.0 reports degrees/s * 16 and m/s² * 100.
        internal static bool TryProject(short[] angularVelocity, short[] gravity, short[] linearAcceleration,
            int axis, bool invert, double timeSeconds, out NoWasGyroSample sample, out int verticalAxis)
        {
            sample = default;
            verticalAxis = -1;
            double gravityLength = Length(gravity);
            if (gravityLength < 800 || gravityLength > 1200 || axis < 0 || axis > AutomaticAxis) return false;

            verticalAxis = 0;
            for (int i = 1; i < 3; i++)
            {
                if (Math.Abs((int)gravity[i]) > Math.Abs((int)gravity[verticalAxis])) verticalAxis = i;
            }

            // Project the complete gyro vector onto vertical to reject roll and pitch motion.
            double rate = (angularVelocity[0] * (double)gravity[0] + angularVelocity[1] * (double)gravity[1]
                + angularVelocity[2] * (double)gravity[2]) / (16.0 * gravityLength);
            if (axis != AutomaticAxis)
            {
                // Preserve the polarity of an existing, correctly mounted manual-axis setup.
                if (Math.Abs((double)gravity[axis]) / gravityLength < 0.65) return false;
                rate *= Math.Sign(gravity[axis]);
            }

            if (invert) rate = -rate;
            sample = new NoWasGyroSample(timeSeconds, rate, Length(angularVelocity) / 16.0,
                Length(linearAcceleration) / 100.0);
            return true;
        }

        private static double Length(short[] vector) => Math.Sqrt(vector[0] * (double)vector[0]
            + vector[1] * (double)vector[1] + vector[2] * (double)vector[2]);
    }

    internal sealed class NoWasYawFeedback
    {
        private const double StationarySeconds = 2.0;
        private const double MaxSampleGapSeconds = 0.25;
        private const double FilterTimeConstantSeconds = 0.1;
        private double lastTime = double.NaN;
        private double stationarySince;
        private int stationaryCount;
        private double stationarySum;
        private double stationaryMin;
        private double stationaryMax;

        internal bool BiasReady { get; private set; }
        internal double Bias { get; private set; }
        internal double RawRate { get; private set; } = double.NaN;
        internal double FilteredRate { get; private set; } = double.NaN;

        internal void Update(NoWasGyroSample sample, bool mayCalibrate)
        {
            if (!mayCalibrate) ResetStationaryWindow();
            double elapsed = sample.TimeSeconds - lastTime;
            if (!double.IsNaN(lastTime) && elapsed <= 0) return;
            if (double.IsNaN(elapsed) || elapsed > MaxSampleGapSeconds)
            {
                ResetStationaryWindow();
                FilteredRate = double.NaN;
            }
            lastTime = sample.TimeSeconds;
            RawRate = sample.YawRate;

            bool stationary = mayCalibrate && sample.AngularSpeed <= 2.0
                && Math.Abs(sample.YawRate) <= 1.5 && sample.LinearAcceleration <= 0.5;
            if (!stationary)
                ResetStationaryWindow();
            else
                ObserveStationarySample(sample);

            double correctedRate = RawRate - Bias;
            FilteredRate = double.IsNaN(FilteredRate) ? correctedRate
                : FilteredRate + (1 - Math.Exp(-elapsed / FilterTimeConstantSeconds)) * (correctedRate - FilteredRate);
        }

        private void ObserveStationarySample(NoWasGyroSample sample)
        {
            if (stationaryCount == 0)
            {
                stationarySince = sample.TimeSeconds;
                stationaryMin = stationaryMax = sample.YawRate;
            }
            stationaryMin = Math.Min(stationaryMin, sample.YawRate);
            stationaryMax = Math.Max(stationaryMax, sample.YawRate);
            if (stationaryMax - stationaryMin > 0.75)
            {
                ResetStationaryWindow();
                return;
            }

            stationarySum += sample.YawRate;
            stationaryCount++;
            if (sample.TimeSeconds - stationarySince < StationarySeconds || stationaryCount < 25) return;

            Bias = stationarySum / stationaryCount;
            BiasReady = true;
            FilteredRate = double.NaN;
            ResetStationaryWindow();
        }

        internal void Reset()
        {
            lastTime = double.NaN;
            RawRate = FilteredRate = double.NaN;
            BiasReady = false;
            Bias = 0;
            ResetStationaryWindow();
        }

        private void ResetStationaryWindow()
        {
            stationaryCount = 0;
            stationarySum = 0;
        }
    }

    internal sealed class NoWasCourseDirectionCheck
    {
        private double lastTime = double.NaN;
        private double lastCourse;
        private double lastRate;
        private double windowSeconds;
        private double courseChange;
        private double gyroChange;
        private int oppositeWindows;

        internal bool DirectionConfirmed { get; private set; }
        internal bool DirectionMismatch { get; private set; }

        internal void Observe(double time, double course, double yawRate)
        {
            if (!NoWasSteering.IsFinite(course) || course < 0 || course > 360
                || !NoWasSteering.IsFinite(yawRate))
            {
                ResetWindow();
                return;
            }

            double dt = time - lastTime;
            // Compass course wraps at north. Reject gaps or single implausible course jumps.
            double delta = (course - lastCourse + 540) % 360 - 180;
            if (double.IsNaN(dt) || dt <= 0 || dt > 0.6 || Math.Abs(delta) > 30)
                ResetWindow();
            else
            {
                windowSeconds += dt;
                courseChange += delta;
                gyroChange += 0.5 * (yawRate + lastRate) * dt;
                if (windowSeconds >= 2)
                {
                    if (Math.Abs(courseChange) >= 4 && Math.Abs(gyroChange) >= 4)
                    {
                        if (Math.Sign(courseChange) != Math.Sign(gyroChange))
                        {
                            if (++oppositeWindows >= 2) DirectionMismatch = true;
                        }
                        else
                        {
                            DirectionConfirmed = true;
                            oppositeWindows = 0;
                        }
                    }
                    else
                        oppositeWindows = 0;

                    windowSeconds = courseChange = gyroChange = 0;
                }
            }
            lastTime = time;
            lastCourse = course;
            lastRate = yawRate;
        }

        // Keep the result across GPS gaps, but never compare across them.
        internal void ResetWindow()
        {
            lastTime = double.NaN;
            oppositeWindows = 0;
            windowSeconds = courseChange = gyroChange = 0;
        }

        internal void Reset()
        {
            DirectionConfirmed = DirectionMismatch = false;
            ResetWindow();
        }
    }
}
