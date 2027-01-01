using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Forms;
using AgLibrary.Logging;
using AgOpenGPS.Hardware.CereaStyle;
using AgOpenGPS.Properties;

namespace AgOpenGPS
{
    public partial class FormGPS
    {
        private const int NoWasPacketTimeoutMs = 500;
        private const int NoWasEncoderTimeoutMs = 750;
        private readonly Stopwatch noWasFixWatch = new Stopwatch();
        private readonly Stopwatch noWasSpeedWatch = new Stopwatch();
        private readonly Stopwatch noWasGuidanceWatch = new Stopwatch();
        private readonly Stopwatch noWasDirectionWatch = new Stopwatch();
        private readonly Stopwatch noWasEncoderWatch = new Stopwatch();
        private readonly Stopwatch noWasDiagnosticsWatch = new Stopwatch();
        private readonly NoWasYawFeedback noWasYawFeedback = new NoWasYawFeedback();
        private readonly NoWasCourseDirectionCheck noWasCourseCheck = new NoWasCourseDirectionCheck();
        private Timer noWasTimer;
        private PhidgetsCereaMotor noWasMotor;
        private TinkerforgeCereaImu noWasImu;
        private int noWasDeviceGeneration;
        private bool noWasConnecting;
        private bool noWasDirectImuConfigured;
        private bool noWasDirectionResetRequested;
        private bool noWasForwardReference;
        private string noWasConnectionError;
        private string noWasOutputError;
        private double noWasSpeedKmh;
        private double noWasTargetAngle;
        private long noWasLastEncoderCount;

        internal string NoWasStatus { get; private set; } = "Phidgets i IMU nisu podešeni.";
        internal double NoWasMotorCommand { get; private set; }
        internal string NoWasYawStatus => $"Vertikala {noWasImu?.VerticalAxis ?? "—"} · Nula "
            + (noWasYawFeedback.BiasReady ? $"{noWasYawFeedback.Bias:F2}°/s" : "čeka mirovanje")
            + (noWasCourseCheck.DirectionMismatch ? " · GPS/IMU smer različit"
                : noWasCourseCheck.DirectionConfirmed ? " · Smer potvrđen" : " · Proveri smer");

        private void InitializeNoWasSteering()
        {
            setAngVel = actAngVel = double.NaN;
            noWasTimer = new Timer { Interval = 50 };
            noWasTimer.Tick += UpdateNoWasSteering;
            noWasTimer.Start();
            ReloadNoWasDeviceSettings();
        }

        internal async void ReloadNoWasDeviceSettings()
        {
            if (noWasTimer == null) return;

            ReleaseNoWasDevices();
            int generation = noWasDeviceGeneration;
            Settings profile = Settings.Default;
            var motorSettings = new PhidgetsCereaMotorSettings
            {
                MotorSerialNumber = profile.setAS_noWasMotorSerial,
                EncoderSerialNumber = profile.setAS_noWasEncoderSerial,
                MaximumTargetVelocity = 1,
                InvertMotorOutput = (profile.setArdSteer_setting0 & 4) != 0,
                OpenTimeoutMilliseconds = 1500
            };
            int axis = profile.setAS_noWasGyroAxis;
            var imuSettings = new TinkerforgeCereaImuSettings
            {
                Enabled = !string.IsNullOrWhiteSpace(profile.setAS_noWasImuUid) && axis >= 0 && axis <= NoWasYawProjection.AutomaticAxis,
                Uid = profile.setAS_noWasImuUid,
                YawAxis = axis == NoWasYawProjection.AutomaticAxis ? 'A' : (char)('X' + axis),
                InvertYawRate = profile.setAS_noWasInvertGyro
            };
            noWasDirectImuConfigured = imuSettings.Enabled;

            if (motorSettings.MotorSerialNumber <= 0 && motorSettings.EncoderSerialNumber <= 0 && !imuSettings.Enabled)
                return;

            var motor = new PhidgetsCereaMotor(motorSettings);
            var imu = new TinkerforgeCereaImu(imuSettings);
            noWasConnecting = true;
            try
            {
                await Task.Run(() =>
                {
                    if (motorSettings.MotorSerialNumber > 0 || motorSettings.EncoderSerialNumber > 0)
                        motor.Connect();
                    if (imuSettings.Enabled)
                        imu.Connect();
                });
                if (generation != noWasDeviceGeneration) return;

                noWasMotor = motor;
                noWasImu = imu;
            }
            catch (Exception ex)
            {
                if (generation == noWasDeviceGeneration)
                    noWasConnectionError = ex.Message;
            }
            finally
            {
                if (generation == noWasDeviceGeneration) noWasConnecting = false;
                if (noWasMotor != motor) motor.Dispose();
                if (noWasImu != imu) imu.Dispose();
            }
        }

        private void ReleaseNoWasDevices()
        {
            noWasDeviceGeneration++;
            noWasConnecting = false;
            noWasConnectionError = null;
            noWasOutputError = null;
            noWasDirectImuConfigured = false;
            noWasDirectionResetRequested = false;
            noWasForwardReference = false;
            noWasDirectionWatch.Reset();
            ReleaseBrickImu();
            StopNoWasSteering();
            noWasMotor?.Dispose();
            noWasImu?.Dispose();
            noWasMotor = null;
            noWasImu = null;
            noWasFixWatch.Reset();
            noWasSpeedWatch.Reset();
            noWasGuidanceWatch.Reset();
            noWasYawFeedback.Reset();
            noWasCourseCheck.Reset();
        }

        private void CloseNoWasSteering()
        {
            noWasTimer?.Dispose();
            noWasTimer = null;
            ReleaseNoWasDevices();
        }

        private void ObserveNoWasFix(byte quality, ushort correctionAge, bool validPosition)
        {
            if (quality == byte.MaxValue) return;
            if (quality == 4 && validPosition && (correctionAge == ushort.MaxValue || correctionAge * 0.01 <= pn.ageAlarm))
                noWasFixWatch.Restart();
            else noWasFixWatch.Reset();
        }

        private void ObserveNoWasSpeed(float speedKmh)
        {
            if (speedKmh == float.MaxValue) return;
            noWasSpeedKmh = speedKmh;
            if (speedKmh >= 0 && !float.IsInfinity(speedKmh)) noWasSpeedWatch.Restart();
            else noWasSpeedWatch.Reset();
        }

        private void ObserveNoWasCourse(double course)
        {
            if (!noWasYawFeedback.BiasReady || !IsNoWasFresh(noWasFixWatch) || !IsNoWasFresh(noWasSpeedWatch)
                || noWasSpeedKmh < NoWasSteering.MinimumSpeedKmh || !HasNoWasForwardMotion())
            {
                noWasCourseCheck.ResetWindow();
                return;
            }
            if (course == float.MaxValue) return; // no new course in this packet
            noWasCourseCheck.Observe(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency,
                course, noWasYawFeedback.FilteredRate);
        }

        private void ObserveNoWasGuidance(bool hasTrack, double angleDegrees)
        {
            if (hasTrack && !mc.isOutOfBounds && !vehicle.isInFreeDriveMode
                && (!isBtnAutoSteerOn || p_254.pgn[p_254.status] == 1))
            {
                noWasTargetAngle = angleDegrees;
                noWasGuidanceWatch.Restart();
            }
            else noWasGuidanceWatch.Reset();
        }

        private void ConfirmNoWasForwardReference()
        {
            noWasForwardReference = noWasDirectionResetRequested && IsNoWasFresh(brickImuWatch)
                && IsNoWasFresh(noWasFixWatch) && IsNoWasFresh(noWasSpeedWatch) && !timerSim.Enabled;
            noWasDirectionResetRequested = false;
        }

        private bool HasNoWasForwardMotion() =>
            (headingFromSource == "Dual" || noWasForwardReference) && !isReverse && !isChangingDirection
            && noWasDirectionWatch.IsRunning && noWasDirectionWatch.ElapsedMilliseconds <= 1500;

        private string GetNoWasInterlock()
        {
            if (noWasConnecting) return "Povezivanje uređaja.";
            if (noWasConnectionError != null) return noWasConnectionError;
            if (noWasOutputError != null) return noWasOutputError;
            if (noWasMotor?.CanArmOutput != true)
            {
                string error = noWasMotor?.MotorError;
                return string.IsNullOrEmpty(error) ? "Phidgets motor nije dostupan." : error;
            }
            if (noWasMotor?.EncoderConnected != true)
            {
                string error = noWasMotor?.EncoderError;
                return string.IsNullOrEmpty(error) ? "Phidgets enkoder nije dostupan." : error;
            }
            if (!Settings.Default.setAS_noWasMotorEnabled) return "Izlaz motora je isključen u podešavanjima.";
            if (!NoWasSteering.IsFinite(actAngVel))
            {
                string error = noWasImu?.LastError;
                return string.IsNullOrEmpty(error) ? "Čekam svež, kalibrisan IMU Brick žiroskop." : error;
            }
            if (!noWasYawFeedback.BiasReady) return "Sačekaj oko 2 s u mestu uz svež RTK FIX da se odredi nula žiroskopa.";
            if (noWasCourseCheck.DirectionMismatch)
                return "GPS i IMU prijavljuju suprotan smer skretanja. Proveri osu i znak žiroskopa pa sačuvaj podešavanja.";
            if (!IsNoWasFresh(noWasFixWatch)) return "Čekam svež RTK FIX.";
            if (!IsNoWasFresh(noWasSpeedWatch)) return "Čekam svežu GPS brzinu.";
            if (!isJobStarted || !IsNoWasFresh(noWasGuidanceWatch) || mc.isOutOfBounds || vehicle.isInFreeDriveMode)
                return "Izaberi važeću liniju navođenja u polju.";
            if (!ahrs.isReverseOn || !HasNoWasForwardMotion())
                return "Za smer Fix, dodirni traktor na mapi da resetuješ smer i vozi napred. Detekcija rikverca mora biti uključena.";
            double minimumSpeed = Math.Max(NoWasSteering.MinimumSpeedKmh, vehicle.minSteerSpeed);
            if (noWasSpeedKmh < minimumSpeed)
                return $"GPS brzina {noWasSpeedKmh:F2} km/h je ispod minimuma {minimumSpeed:F1} km/h.";
            if (noWasSpeedKmh > vehicle.maxSteerSpeed)
                return $"GPS brzina {noWasSpeedKmh:F2} km/h je iznad maksimuma {vehicle.maxSteerSpeed:F1} km/h.";
            if (Settings.Default.setAS_noWasGyroAxis == NoWasYawProjection.AutomaticAxis && !noWasCourseCheck.DirectionConfirmed)
                return "Za Auto osu potvrdi smer žiroskopa kratkim ručnim skretanjem uz RTK FIX.";
            if (!NoWasSteering.IsFinite(vehicle.VehicleConfig.Wheelbase) || vehicle.VehicleConfig.Wheelbase <= 0
                || !NoWasSteering.IsFinite(vehicle.maxSteerAngle) || vehicle.maxSteerAngle <= 0
                || vehicle.maxSteerAngle >= 90) return "Proveri međuosovinsko rastojanje i Max Steer Angle.";
            return null;
        }

        private bool TryStartNoWasSteering()
        {
            if (timerSim.Enabled) return true;

            string reason = GetNoWasInterlock();
            if (reason == null && noWasMotor.TryArmOutput())
            {
                noWasLastEncoderCount = noWasMotor.EncoderCounts;
                noWasEncoderWatch.Reset();
                return true;
            }

            NoWasStatus = reason ?? (string.IsNullOrEmpty(noWasMotor.LastError)
                ? "Phidgets nije spreman za uključivanje."
                : noWasMotor.LastError);
            Log.EventWriter("Phidgets AutoSteer not engaged: " + NoWasStatus);
            TimedMessageBox(3500, "AutoSteer – Phidgets", NoWasStatus);
            return false;
        }

        private void StopNoWasSteering()
        {
            noWasMotor?.DisarmOutput();
            NoWasMotorCommand = 0;
            noWasEncoderWatch.Reset();
            noWasDiagnosticsWatch.Reset();
            if (!isBtnAutoSteerOn || timerSim.Enabled) return;

            isBtnAutoSteerOn = false;
            btnAutoSteer.Image = trk.isAutoSnapToPivot ? Resources.AutoSteerOffSnapToPivot : Resources.AutoSteerOff;
            if (sounds.isSteerSoundOn) sounds.sndAutoSteerOff.Play();
        }

        private void UpdateNoWasSteering(object sender, EventArgs e)
        {
            if (timerSim.Enabled)
            {
                NoWasStatus = "AOG simulator · izlaz motora je isključen.";
                StopNoWasSteering();
                setAngVel = actAngVel = double.NaN;
                noWasYawFeedback.Reset();
                noWasCourseCheck.Reset();
                return;
            }

            noWasMotor?.RefreshEncoderPosition();
            UpdateNoWasFeedback(out double estimatedAngle);
            string reason = GetNoWasInterlock();
            if (reason != null || !isBtnAutoSteerOn || noWasMotor?.OutputArmed != true)
            {
                NoWasStatus = reason ?? (noWasMotor.UsesManualCutoff
                    ? "Phidgets 1065 spreman · ručni prekidač."
                    : "Spremno. Uključi AutoSteer na glavnom ekranu.");
                if (reason != null && isBtnAutoSteerOn) Log.EventWriter("Phidgets AutoSteer OFF: " + reason);
                StopNoWasSteering();
                return;
            }

            Settings profile = Settings.Default;
            double angle = Math.Max(-vehicle.maxSteerAngle, Math.Min(vehicle.maxSteerAngle, noWasTargetAngle));
            double error = angle - estimatedAngle;
            double command = NoWasSteering.ComputeCommand(error, Math.Max(0.5, vehicle.deadZoneHeading * 0.01),
                profile.setAS_Kp, profile.setAS_minSteerPWM, profile.setAS_lowSteerPWM, profile.setAS_highSteerPWM);

            if (Math.Abs(estimatedAngle) >= vehicle.maxSteerAngle && Math.Sign(command) == Math.Sign(estimatedAngle))
                command = 0;

            if (!CheckNoWasEncoder(command) || !noWasMotor.TryApplyCommand(command))
            {
                noWasOutputError = string.IsNullOrEmpty(noWasMotor.LastError)
                    ? "AutoSteer isključen. Nema pomeranja Phidgets enkodera. Proveri uređaj i sačuvaj podešavanja za novo povezivanje."
                    : noWasMotor.LastError;
                NoWasStatus = noWasOutputError;
                Log.EventWriter("Phidgets AutoSteer OFF: " + NoWasStatus);
                StopNoWasSteering();
                return;
            }

            NoWasMotorCommand = noWasMotor.LastTargetVelocity;
            mc.pwmDisplay = (byte)Math.Round(Math.Abs(NoWasMotorCommand) * 255);
            if (!noWasDiagnosticsWatch.IsRunning || noWasDiagnosticsWatch.ElapsedMilliseconds >= 1000)
            {
                Log.EventWriter($"No-WAS v={noWasSpeedKmh:F2} km/h, vertical={noWasImu.VerticalAxis}, "
                    + $"gyro={noWasYawFeedback.RawRate:F3}, zero={noWasYawFeedback.Bias:F3}, "
                    + $"yaw={actAngVel:F3} deg/s, target={angle:F2}, estimated={estimatedAngle:F2} deg, "
                    + $"command={command:F3}, motor={NoWasMotorCommand:F3}, encoder={noWasMotor.EncoderCounts}");
                noWasDiagnosticsWatch.Restart();
            }
            NoWasStatus = noWasMotor.UsesManualCutoff
                ? "AutoSteer aktivan · Phidgets 1065 · ručni prekidač."
                : "AutoSteer aktivan · Phidgets / IMU Brick.";
        }

        private bool CheckNoWasEncoder(double command)
        {
            long count = noWasMotor.EncoderCounts;
            if (Math.Abs(command) < 0.15)
            {
                noWasEncoderWatch.Reset();
                noWasLastEncoderCount = count;
                return true;
            }

            if (!noWasEncoderWatch.IsRunning || count != noWasLastEncoderCount)
            {
                noWasLastEncoderCount = count;
                noWasEncoderWatch.Restart();
            }

            return noWasEncoderWatch.ElapsedMilliseconds <= NoWasEncoderTimeoutMs;
        }

        private void UpdateNoWasFeedback(out double angle)
        {
            noWasImu?.Refresh();
            if (noWasImu != null && noWasImu.TryGetImuSample(out var sample, out bool validYaw,
                out double heading, out double roll, out double pitch))
            {
                ApplyBrickImuOrientation(heading, roll, pitch);
                if (validYaw)
                {
                    bool mayCalibrate = !isBtnAutoSteerOn && IsNoWasFresh(noWasFixWatch)
                        && IsNoWasFresh(noWasSpeedWatch) && noWasSpeedKmh <= 0.2;
                    noWasYawFeedback.Update(sample, mayCalibrate);
                }
                else
                {
                    noWasYawFeedback.Reset();
                    noWasCourseCheck.ResetWindow();
                }
            }
            else
            {
                noWasYawFeedback.Reset();
                noWasCourseCheck.ResetWindow();
                if (noWasDirectImuConfigured) ReleaseBrickImu();
            }

            actAngVel = noWasYawFeedback.FilteredRate;
            if (!NoWasSteering.TryEstimateAngle(noWasSpeedKmh, vehicle.VehicleConfig.Wheelbase, actAngVel, out angle)
                || !noWasYawFeedback.BiasReady || !IsNoWasFresh(noWasFixWatch)
                || !IsNoWasFresh(noWasSpeedWatch) || !HasNoWasForwardMotion()) angle = 0;

            setAngVel = NoWasSteering.IsFinite(vehicle.VehicleConfig.Wheelbase) && vehicle.VehicleConfig.Wheelbase > 0
                && IsNoWasFresh(noWasFixWatch) && IsNoWasFresh(noWasSpeedWatch) && IsNoWasFresh(noWasGuidanceWatch)
                ? NoWasSteering.RequiredYawRate(noWasSpeedKmh, vehicle.VehicleConfig.Wheelbase, noWasTargetAngle)
                : double.NaN;

            mc.actualSteerAngleDegrees = angle;
            mc.actualSteerAngleChart = (short)Math.Round(angle * 100);
            mc.pwmDisplay = 0;
            if (noWasMotor?.CanArmOutput == true && noWasMotor.EncoderConnected && NoWasSteering.IsFinite(actAngVel)
                && noWasYawFeedback.BiasReady && !noWasCourseCheck.DirectionMismatch)
                steerModuleConnectedCounter = 0;
        }

        private static bool IsNoWasFresh(Stopwatch watch) =>
            watch.IsRunning && watch.ElapsedMilliseconds <= NoWasPacketTimeoutMs;
    }
}
