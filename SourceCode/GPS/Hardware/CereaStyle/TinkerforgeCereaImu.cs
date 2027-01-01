using System;
using System.Diagnostics;
using Tinkerforge;

namespace AgOpenGPS.Hardware.CereaStyle
{
    public sealed class TinkerforgeCereaImu : IDisposable
    {
        private const int CallbackPeriodMilliseconds = 50;
        private const int MaximumSampleAgeMilliseconds = 250;
        private const int GyroscopeCalibrationMask = 0x30;
        private readonly TinkerforgeCereaImuSettings settings;
        private readonly object sampleLock = new object();
        private IPConnection ipConnection;
        private BrickIMUV2 imu;
        private long sampleTimestamp;
        private bool connected;
        private bool gyroCalibrated;
        private bool projectionValid;
        private bool disposed;
        private int yawAxisIndex;
        private int verticalAxis = -1;
        private double headingDegrees = 99999.0;
        private double rollDegrees = 88888.0;
        private double pitchDegrees;
        private NoWasGyroSample gyroSample;
        private string lastError = string.Empty;

        public TinkerforgeCereaImu(TinkerforgeCereaImuSettings settings)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public bool Connected { get { lock (sampleLock) return connected; } }
        public double HeadingDegrees { get { lock (sampleLock) return headingDegrees; } }
        public double RollDegrees { get { lock (sampleLock) return rollDegrees; } }
        public double PitchDegrees { get { lock (sampleLock) return pitchDegrees; } }
        public double SampleAgeMilliseconds { get { lock (sampleLock) return GetSampleAgeMilliseconds(); } }
        public double YawRateDegreesPerSecond => TryGetYawRate(out var rate) ? rate : double.NaN;
        public string LastError { get { lock (sampleLock) return lastError; } }
        internal string VerticalAxis { get { lock (sampleLock) return verticalAxis < 0 ? "—" : ((char)('X' + verticalAxis)).ToString(); } }

        public void Connect()
        {
            if (disposed) throw new ObjectDisposedException(nameof(TinkerforgeCereaImu));
            Close();

            if (!settings.Enabled)
            {
                SetError("IMU je isključen u podešavanjima.");
                return;
            }

            if (string.IsNullOrWhiteSpace(settings.Uid))
            {
                SetError("Unesi UID IMU Brick 2.0.");
                return;
            }

            int axisIndex = settings.YawAxis == 'A' ? NoWasYawProjection.AutomaticAxis : settings.YawAxis - 'X';
            if (axisIndex < 0 || axisIndex > NoWasYawProjection.AutomaticAxis)
            {
                SetError("Izaberi Auto, X, Y ili Z za osu žiroskopa.");
                return;
            }

            try
            {
                var connection = new IPConnection();
                connection.SetAutoReconnect(false);
                connection.SetTimeout(500);
                lock (sampleLock) ipConnection = connection;
                connection.Disconnected += OnDisconnected;
                connection.Connect(settings.Host, settings.Port);

                var brick = new BrickIMUV2(settings.Uid.Trim(), connection);
                brick.GetIdentity(out _, out _, out _, out _, out _, out int identifier);
                if (identifier != BrickIMUV2.DEVICE_IDENTIFIER)
                    throw new InvalidOperationException("Izabrani UID nije IMU Brick 2.0.");

                lock (sampleLock)
                {
                    imu = brick;
                    yawAxisIndex = axisIndex;
                    connected = true;
                    lastError = string.Empty;
                }
                brick.AllDataCallback += OnAllData;
                brick.SetResponseExpected(BrickIMUV2.FUNCTION_SET_ALL_DATA_PERIOD, true);
                brick.SetAllDataPeriod(CallbackPeriodMilliseconds);
            }
            catch (Exception ex)
            {
                Close();
                SetError("IMU veza nije uspostavljena. " + ex.Message);
            }
        }

        public bool TryGetYawRate(out double degreesPerSecond)
        {
            return TryGetSteeringSample(out degreesPerSecond, out _, out _, out _);
        }

        public bool TryGetSteeringSample(out double rate, out double heading, out double roll, out double pitch)
        {
            bool fresh = TryGetImuSample(out var sample, out bool validYaw, out heading, out roll, out pitch);
            rate = fresh && validYaw ? sample.YawRate : 0;
            return fresh && validYaw;
        }

        internal bool TryGetImuSample(out NoWasGyroSample sample, out bool validYaw,
            out double heading, out double roll, out double pitch)
        {
            lock (sampleLock)
            {
                heading = headingDegrees;
                roll = rollDegrees;
                pitch = pitchDegrees;
                sample = gyroSample;
                bool fresh = connected && GetSampleAgeMilliseconds() <= MaximumSampleAgeMilliseconds;
                validYaw = fresh && gyroCalibrated && projectionValid;
                return fresh;
            }
        }

        public void Refresh()
        {
            lock (sampleLock)
            {
                if (!connected) return;
                if (GetSampleAgeMilliseconds() > MaximumSampleAgeMilliseconds)
                    lastError = "Čeka se sveže očitavanje IMU Brick.";
                else if (!gyroCalibrated)
                    lastError = "Žiroskop IMU Brick još nije kalibrisan.";
                else if (!projectionValid)
                    lastError = verticalAxis < 0 ? "IMU Brick nema validan vektor gravitacije."
                        : $"Izabrana je pogrešna osa žiroskopa. Vertikalna osa je {VerticalAxis}. Izaberi Auto.";
                else
                    lastError = string.Empty;
            }
        }

        public string GetStatusText()
        {
            lock (sampleLock)
            {
                return "IMU " + (connected ? "povezan" : "odspojen")
                    + ", pravac " + headingDegrees.ToString("0.0") + "°, nagib " + rollDegrees.ToString("0.0") + "°"
                    + (string.IsNullOrWhiteSpace(lastError) ? string.Empty : ". " + lastError);
            }
        }

        private void OnAllData(BrickIMUV2 sender, short[] acceleration, short[] magneticField,
            short[] angularVelocity, short[] orientation, short[] quaternion, short[] linearAcceleration,
            short[] gravityVector, short temperature, byte calibrationStatus)
        {
            lock (sampleLock)
            {
                if (!ReferenceEquals(imu, sender) || !connected) return;

                headingDegrees = NormalizeDegrees(orientation[0] / 16.0 + settings.HeadingOffsetDegrees);
                rollDegrees = orientation[1] / 16.0;
                pitchDegrees = orientation[2] / 16.0;
                gyroCalibrated = (calibrationStatus & GyroscopeCalibrationMask) == GyroscopeCalibrationMask;
                sampleTimestamp = Stopwatch.GetTimestamp();
                projectionValid = NoWasYawProjection.TryProject(angularVelocity, gravityVector, linearAcceleration,
                    yawAxisIndex, settings.InvertYawRate, sampleTimestamp / (double)Stopwatch.Frequency,
                    out gyroSample, out verticalAxis);
            }
        }

        private void OnDisconnected(IPConnection sender, short reason)
        {
            lock (sampleLock)
            {
                if (!ReferenceEquals(ipConnection, sender)) return;
                ClearSample();
                lastError = "Veza sa Brick Daemon je prekinuta.";
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Close();
        }

        private void Close()
        {
            IPConnection connection;
            BrickIMUV2 brick;
            lock (sampleLock)
            {
                connection = ipConnection;
                brick = imu;
                ipConnection = null;
                imu = null;
                ClearSample();
            }

            if (brick != null) brick.AllDataCallback -= OnAllData;
            if (connection == null) return;
            connection.Disconnected -= OnDisconnected;
            try
            {
                connection.Disconnect();
            }
            catch (NotConnectedException)
            {
            }
        }

        private void ClearSample()
        {
            connected = false;
            gyroCalibrated = false;
            projectionValid = false;
            verticalAxis = -1;
            gyroSample = default;
            sampleTimestamp = 0;
            headingDegrees = 99999.0;
            rollDegrees = 88888.0;
            pitchDegrees = 0.0;
        }

        private void SetError(string error)
        {
            lock (sampleLock) lastError = error;
        }

        private double GetSampleAgeMilliseconds()
        {
            if (sampleTimestamp == 0) return double.PositiveInfinity;
            return (Stopwatch.GetTimestamp() - sampleTimestamp) * 1000.0 / Stopwatch.Frequency;
        }

        private static double NormalizeDegrees(double degrees)
        {
            degrees %= 360.0;
            return degrees < 0.0 ? degrees + 360.0 : degrees;
        }
    }

    public sealed class TinkerforgeCereaImuSettings
    {
        public bool Enabled { get; set; }
        public string Host { get; set; } = "localhost";
        public int Port { get; set; } = 4223;
        public string Uid { get; set; } = string.Empty;
        public double HeadingOffsetDegrees { get; set; }
        public bool FeedAogAhrs { get; set; } = true;
        public char YawAxis { get; set; } = 'Z';
        public bool InvertYawRate { get; set; }
    }
}
