using System;
using Phidget22;
using Phidget22.Events;

namespace AgOpenGPS.Hardware.CereaStyle
{
    public sealed class PhidgetsCereaMotor : IDisposable
    {
        private const int OutputWatchdogMilliseconds = 500;
        private readonly PhidgetsCereaMotorSettings settings;
        private readonly object channelLock = new object();
        private volatile DCMotor motor;
        private volatile Encoder encoder;
        private bool disposed;
        private bool outputArmed;
        private bool watchdogStarted;
        private volatile string motorFault;
        private volatile string encoderFault;
        private string failsafeMessage = string.Empty;

        public PhidgetsCereaMotor(PhidgetsCereaMotorSettings settings)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public bool MotorConnected => motor != null && motorFault == null;
        public bool EncoderConnected => encoder != null && encoderFault == null;
        public bool FailsafeAvailable { get; private set; }
        public bool UsesManualCutoff { get; private set; }
        public bool CanArmOutput => MotorConnected && (FailsafeAvailable || UsesManualCutoff);
        public bool OutputArmed => outputArmed && MotorConnected;
        public long EncoderCounts { get; private set; }
        public double LastTargetVelocity { get; private set; }
        public string MotorError => motorFault ?? failsafeMessage;
        public string EncoderError => encoderFault ?? string.Empty;
        public string LastError
        {
            get
            {
                string motorError = MotorError;
                string encoderError = EncoderError;
                if (motorError.Length == 0) return encoderError;
                return encoderError.Length == 0 ? motorError : motorError + " " + encoderError;
            }
        }

        public void Connect()
        {
            if (disposed) throw new ObjectDisposedException(nameof(PhidgetsCereaMotor));
            CloseChannels();
            motorFault = null;
            encoderFault = null;
            failsafeMessage = string.Empty;
            EncoderCounts = 0;
            ConnectMotor();
            ConnectEncoder();
        }

        private void ConnectMotor()
        {
            int serial = settings.MotorSerialNumber > 0 ? settings.MotorSerialNumber : settings.SerialNumber;
            if (serial <= 0)
            {
                motorFault = "Unesi serijski broj Phidgets motora.";
                return;
            }

            try
            {
                var channel = new DCMotor { DeviceSerialNumber = serial, Channel = settings.MotorChannel, IsLocal = true };
                motor = channel;
                channel.Detach += OnMotorDetach;
                channel.Error += OnMotorError;
                channel.Open(settings.OpenTimeoutMilliseconds);

                // Legacy USB controllers reject even probing EnableFailsafe. Query the capability first.
                try
                {
                    FailsafeAvailable = channel.MinFailsafeTime <= OutputWatchdogMilliseconds
                        && channel.MaxFailsafeTime >= OutputWatchdogMilliseconds;
                    if (!FailsafeAvailable)
                        failsafeMessage = "Phidgets " + channel.DeviceSKU + " nema potreban hardverski failsafe od 500 ms.";
                }
                catch (PhidgetException ex) when (ex.ErrorCode == ErrorCode.Unsupported)
                {
                    UsesManualCutoff = SupportsManualCutoff(channel.DeviceID, channel.DeviceVersion,
                        channel.IsLocal, channel.Channel);
                    if (!UsesManualCutoff)
                        failsafeMessage = "Phidgets " + channel.DeviceSKU + " ne podržava hardverski failsafe.";
                }
            }
            catch (Exception ex)
            {
                motorFault = "Phidgets motor #" + serial + ": " + ex.Message;
                CloseMotor();
            }
        }

        private void ConnectEncoder()
        {
            int serial = settings.EncoderSerialNumber > 0 ? settings.EncoderSerialNumber : settings.SerialNumber;
            if (serial <= 0) return;

            try
            {
                var channel = new Encoder { DeviceSerialNumber = serial, Channel = settings.EncoderChannel, IsLocal = true };
                encoder = channel;
                channel.Detach += OnEncoderDetach;
                channel.Error += OnEncoderError;
                channel.Open(settings.OpenTimeoutMilliseconds);
                EncoderCounts = channel.Position;
            }
            catch (Exception ex)
            {
                encoderFault = "Phidgets enkoder #" + serial + ": " + ex.Message;
                CloseEncoder();
            }
        }

        public bool TryArmOutput()
        {
            if (!CanArmOutput || !EncoderConnected) return false;
            if (OutputArmed) return true;

            if (!IsFinite(settings.MaximumTargetVelocity) || settings.MaximumTargetVelocity <= 0.0
                || settings.MaximumTargetVelocity > 1.0 || !IsFinite(settings.Acceleration) || settings.Acceleration <= 0.0)
            {
                motorFault = "Phidgets brzina ili ubrzanje su izvan dozvoljenog opsega.";
                return false;
            }

            try
            {
                motor.Acceleration = Math.Max(motor.MinAcceleration, Math.Min(settings.Acceleration, motor.MaxAcceleration));
                motor.TargetVelocity = 0.0;
                if (FailsafeAvailable)
                {
                    if (!watchdogStarted)
                    {
                        motor.EnableFailsafe(OutputWatchdogMilliseconds);
                        watchdogStarted = true;
                    }
                    motor.ResetFailsafe();
                }

                if (!MotorConnected || !EncoderConnected) return false;
                outputArmed = true;
                return true;
            }
            catch (Exception ex)
            {
                motorFault = "Phidgets izlaz nije spreman. " + ex.Message;
                DisarmOutput();
                return false;
            }
        }

        public bool TryApplyCommand(double normalizedCommand)
        {
            if (!OutputArmed || !EncoderConnected || !IsFinite(normalizedCommand))
            {
                DisarmOutput();
                return false;
            }

            double command = Math.Max(-1.0, Math.Min(normalizedCommand, 1.0));
            double direction = settings.InvertMotorOutput ? -1.0 : 1.0;
            double targetVelocity = command * settings.MaximumTargetVelocity * direction;
            try
            {
                motor.TargetVelocity = targetVelocity;
                LastTargetVelocity = targetVelocity;
                if (watchdogStarted) motor.ResetFailsafe();
                if (OutputArmed && EncoderConnected) return true;
            }
            catch (Exception ex)
            {
                motorFault = "Phidgets komanda nije uspela. " + ex.Message;
            }

            DisarmOutput();
            return false;
        }

        public void ApplyCommand(double normalizedCommand)
        {
            TryApplyCommand(normalizedCommand);
        }

        public void DisarmOutput()
        {
            bool sendNeutral = outputArmed || LastTargetVelocity != 0.0;
            outputArmed = false;
            if (motor == null || (!sendNeutral && !watchdogStarted)) return;

            try
            {
                if (sendNeutral) motor.TargetVelocity = 0.0;
                LastTargetVelocity = 0.0;
                if (watchdogStarted && MotorConnected) motor.ResetFailsafe();
            }
            catch (Exception ex)
            {
                LastTargetVelocity = 0.0;
                motorFault = "Phidgets neutralni izlaz nije potvrđen. " + ex.Message;
            }
        }

        public void Stop()
        {
            DisarmOutput();
        }

        public void ResetEncoderZero()
        {
            if (!EncoderConnected) return;
            try
            {
                encoder.Position = 0;
                EncoderCounts = 0;
            }
            catch (Exception ex)
            {
                encoderFault = "Phidgets enkoder nije resetovan. " + ex.Message;
            }
        }

        public void RefreshEncoderPosition()
        {
            if (!EncoderConnected) return;
            try
            {
                EncoderCounts = encoder.Position;
            }
            catch (Exception ex)
            {
                encoderFault = "Očitavanje Phidgets enkodera nije uspelo. " + ex.Message;
            }
        }

        private void OnMotorDetach(object sender, DetachEventArgs e)
        {
            lock (channelLock)
            {
                if (ReferenceEquals(sender, motor)) motorFault = "Phidgets motor je odspojen.";
            }
        }

        private void OnMotorError(object sender, ErrorEventArgs e)
        {
            lock (channelLock)
            {
                if (ReferenceEquals(sender, motor)) motorFault = "Greška Phidgets motora. " + e.Description;
            }
        }

        private void OnEncoderDetach(object sender, DetachEventArgs e)
        {
            lock (channelLock)
            {
                if (ReferenceEquals(sender, encoder)) encoderFault = "Phidgets enkoder je odspojen.";
            }
        }

        private void OnEncoderError(object sender, ErrorEventArgs e)
        {
            lock (channelLock)
            {
                if (ReferenceEquals(sender, encoder)) encoderFault = "Greška Phidgets enkodera. " + e.Description;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            CloseChannels();
        }

        private void CloseChannels()
        {
            DisarmOutput();
            CloseMotor();
            CloseEncoder();
        }

        private void CloseMotor()
        {
            DCMotor channel;
            lock (channelLock)
            {
                channel = motor;
                motor = null;
            }

            outputArmed = false;
            watchdogStarted = false;
            FailsafeAvailable = false;
            UsesManualCutoff = false;
            LastTargetVelocity = 0.0;
            if (channel == null) return;
            channel.Detach -= OnMotorDetach;
            channel.Error -= OnMotorError;
            CloseChannel(channel);
        }

        private void CloseEncoder()
        {
            Encoder channel;
            lock (channelLock)
            {
                channel = encoder;
                encoder = null;
            }

            if (channel == null) return;
            channel.Detach -= OnEncoderDetach;
            channel.Error -= OnEncoderError;
            CloseChannel(channel);
        }

        private static void CloseChannel(Phidget channel)
        {
            try { channel.Close(); } catch (PhidgetException) { }
            try { channel.Dispose(); } catch (PhidgetException) { }
        }

        private static bool SupportsManualCutoff(DeviceID deviceId, int deviceVersion, bool local, int channel) =>
            deviceId == DeviceID.PN_1065 && deviceVersion == 101 && local && channel == 0;

        private static bool IsFinite(double value)
        {
            return !double.IsInfinity(value) && !double.IsNaN(value);
        }
    }

    public sealed class PhidgetsCereaMotorSettings
    {
        public string Driver { get; set; } = "phidget22";
        public int SerialNumber { get; set; }
        public int MotorSerialNumber { get; set; }
        public int EncoderSerialNumber { get; set; }
        public int MotorChannel { get; set; }
        public int EncoderChannel { get; set; }
        public int OpenTimeoutMilliseconds { get; set; } = 5000;
        public double MaximumTargetVelocity { get; set; } = 0.35;
        public double Acceleration { get; set; } = 4.0;
        public bool InvertMotorOutput { get; set; }
    }
}
