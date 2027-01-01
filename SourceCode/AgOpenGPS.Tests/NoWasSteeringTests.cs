using System;
using AgOpenGPS.Hardware.CereaStyle;
using NUnit.Framework;

namespace AgOpenGPS.Tests
{
    public class NoWasSteeringTests
    {
        private static readonly short[] ZeroAcceleration = { 0, 0, 0 };

        [Test]
        public void AutomaticProjectionRejectsRollOnTiltedGround()
        {
            short[] gravity = { 588, 0, 784 };
            Assert.That(NoWasYawProjection.TryProject(new short[] { 64, 0, -48 }, gravity, ZeroAcceleration,
                NoWasYawProjection.AutomaticAxis, false, 1, out var roll, out int verticalAxis), Is.True);
            Assert.That(verticalAxis, Is.EqualTo(2));
            Assert.That(roll.YawRate, Is.EqualTo(0).Within(0.001));

            Assert.That(NoWasYawProjection.TryProject(new short[] { 48, 0, 64 }, gravity, ZeroAcceleration,
                NoWasYawProjection.AutomaticAxis, false, 1, out var yaw, out _), Is.True);
            Assert.That(yaw.YawRate, Is.EqualTo(5).Within(0.001));
        }

        [Test]
        public void AutomaticProjectionDoesNotChangeSignWhenTheMountingIsReversed()
        {
            Assert.That(NoWasYawProjection.TryProject(new short[] { 0, 0, -48 }, new short[] { 0, 0, -981 },
                ZeroAcceleration, NoWasYawProjection.AutomaticAxis, false, 1, out var sample, out _), Is.True);
            Assert.That(sample.YawRate, Is.EqualTo(3).Within(0.001));
        }

        [Test]
        public void ManualProjectionRejectsHorizontalAxisAndPreservesLegacyPolarity()
        {
            short[] gravity = { 0, 0, -981 };
            short[] rotation = { 0, 0, 32 };
            Assert.That(NoWasYawProjection.TryProject(rotation, gravity, ZeroAcceleration,
                0, false, 1, out _, out int verticalAxis), Is.False);
            Assert.That(verticalAxis, Is.EqualTo(2));
            Assert.That(NoWasYawProjection.TryProject(rotation, gravity, ZeroAcceleration,
                2, true, 1, out var sample, out _), Is.True);
            Assert.That(sample.YawRate, Is.EqualTo(-2).Within(0.001));
            Assert.That(NoWasYawProjection.TryProject(rotation, ZeroAcceleration, ZeroAcceleration,
                NoWasYawProjection.AutomaticAxis, false, 1, out _, out _), Is.False);
        }

        [Test]
        public void StationaryZeroPreventsSteeringCommandFromConstantGyroOffset()
        {
            var feedback = new NoWasYawFeedback();
            const double offset = 0.35;
            for (int i = 0; i < 45; i++)
                feedback.Update(new NoWasGyroSample(i * 0.05, offset, offset, 0), true);

            Assert.That(feedback.BiasReady, Is.True);
            Assert.That(feedback.Bias, Is.EqualTo(offset).Within(1e-9));
            feedback.Update(new NoWasGyroSample(2.25, offset, offset, 0), false);
            Assert.That(NoWasSteering.TryEstimateAngle(5, 3.3, feedback.FilteredRate, out double estimated), Is.True);
            Assert.That(estimated, Is.EqualTo(0).Within(1e-9));
            Assert.That(NoWasSteering.ComputeCommand(-estimated, 0.5, 50, 25, 60, 180), Is.Zero);

            // The same uncorrected offset falsely indicated a turn beyond the deadband.
            Assert.That(NoWasSteering.TryEstimateAngle(5, 3.3, offset, out double uncorrected), Is.True);
            Assert.That(uncorrected, Is.GreaterThan(0.5));
        }

        [Test]
        public void ZeroCalibrationDoesNotCountDuplicateOrMovingSamples()
        {
            var feedback = new NoWasYawFeedback();
            for (int i = 0; i < 100; i++)
                feedback.Update(new NoWasGyroSample(1, 0.35, 0.35, 0), true);
            Assert.That(feedback.BiasReady, Is.False);

            for (int i = 0; i < 100; i++)
                feedback.Update(new NoWasGyroSample(1.05 + i * 0.05, 0.35, 0.35, 0), false);
            Assert.That(feedback.BiasReady, Is.False);

            for (int i = 0; i < 60; i++)
                feedback.Update(new NoWasGyroSample(6.05 + i * 0.05, 0.35, 3, 0), true);
            Assert.That(feedback.BiasReady, Is.False);

            for (int i = 0; i < 45; i++)
                feedback.Update(new NoWasGyroSample(9.05 + i * 0.05, 0.35, 0.35, 0), true);
            Assert.That(feedback.BiasReady, Is.True);
            feedback.Reset();
            Assert.That(feedback.BiasReady, Is.False);
            Assert.That(double.IsNaN(feedback.FilteredRate), Is.True);
        }

        [TestCase(3.0)]
        [TestCase(-3.0)]
        public void BiasCorrectionDoesNotLearnAwayARealTurn(double yawRate)
        {
            var feedback = new NoWasYawFeedback();
            for (int i = 0; i < 45; i++)
                feedback.Update(new NoWasGyroSample(i * 0.05, 0.25, 0.25, 0), true);
            for (int i = 45; i < 65; i++)
                feedback.Update(new NoWasGyroSample(i * 0.05, yawRate + 0.25, Math.Abs(yawRate + 0.25), 0), false);
            Assert.That(feedback.Bias, Is.EqualTo(0.25).Within(1e-9));
            Assert.That(feedback.FilteredRate, Is.EqualTo(yawRate).Within(0.01));
        }

        [Test]
        public void MotorCommandIsContinuousAtDeadbandSymmetricAndLimited()
        {
            double Command(double error) => NoWasSteering.ComputeCommand(error, 0.5, 50, 25, 60, 180);
            Assert.That(Command(0.5), Is.Zero);
            Assert.That(Command(0.51), Is.GreaterThan(0).And.LessThan(0.01));
            Assert.That(Command(-1.5), Is.EqualTo(-Command(1.5)).Within(1e-9));
            Assert.That(Command(50), Is.EqualTo(180 / 255.0).Within(1e-9));
            Assert.That(Command(double.NaN), Is.Zero);
        }

        [Test]
        public void CourseCheckHandlesNorthCrossingAndDetectsConsistentlyOppositeTurn()
        {
            var check = new NoWasCourseDirectionCheck();
            for (int i = 0; i <= 50; i++) check.Observe(i * 0.1, (358 + i * 0.3) % 360, 3);
            Assert.That(check.DirectionConfirmed, Is.True);
            Assert.That(check.DirectionMismatch, Is.False);
            check.Reset();
            for (int i = 0; i <= 50; i++) check.Observe(i * 0.1, (358 + i * 0.3) % 360, -3);
            Assert.That(check.DirectionMismatch, Is.True);
            check.ResetWindow();
            Assert.That(check.DirectionMismatch, Is.True);
            check.Reset();
            Assert.That(check.DirectionMismatch, Is.False);
        }
    }
}
