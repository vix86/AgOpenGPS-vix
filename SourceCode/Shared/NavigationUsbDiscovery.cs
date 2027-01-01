using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Phidget22;
using Phidget22.Events;
using Tinkerforge;

namespace AgOpenGPS.Hardware
{
    public static class NavigationUsbDiscovery
    {
        private const int CollectionWindowMilliseconds = 850;
        private const int ScanDeadlineMilliseconds = 2500;

        public static async Task<NavigationUsbDiscoveryResult> ScanAsync(CancellationToken cancellationToken = default)
        {
            var imuScan = ScanWithDeadlineAsync(FindImuAsync, "IMU Brick", cancellationToken);
            var phidgetsScan = ScanWithDeadlineAsync(FindPhidgetsAsync, "Phidgets", cancellationToken);
            await Task.WhenAll(imuScan, phidgetsScan).ConfigureAwait(false);

            var imu = await imuScan.ConfigureAwait(false);
            var phidgets = await phidgetsScan.ConfigureAwait(false);
            return new NavigationUsbDiscoveryResult(imu.Candidates, phidgets.Candidates, imu.Error, phidgets.Error);
        }

        public static async Task<string> FindSingleImuUidAsync(CancellationToken cancellationToken)
        {
            var result = await ScanWithDeadlineAsync(FindImuAsync, "IMU Brick", cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(result.Error)) throw new InvalidOperationException(result.Error);
            if (result.Candidates.Count != 1)
                throw new InvalidOperationException(result.Candidates.Count == 0 ? "No IMU Brick 2.0 detected."
                    : "Multiple IMU Bricks detected. Select the correct UID in the AgOpenGPS vehicle settings.");
            return result.Candidates[0];
        }

        private static async Task<ProbeResult<T>> ScanWithDeadlineAsync<T>(
            Func<CancellationToken, Task<IReadOnlyList<T>>> probe, string device, CancellationToken cancellationToken)
        {
            var scanTask = Task.Run(async () =>
            {
                try
                {
                    return new ProbeResult<T>(await probe(cancellationToken).ConfigureAwait(false), string.Empty);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    return new ProbeResult<T>(Array.Empty<T>(), device + ": " + ex.Message);
                }
            }, cancellationToken);

            var deadline = Task.Delay(ScanDeadlineMilliseconds, cancellationToken);
            if (await Task.WhenAny(scanTask, deadline).ConfigureAwait(false) == scanTask)
                return await scanTask.ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            return new ProbeResult<T>(Array.Empty<T>(), device + ": isteklo vreme za pretragu.");
        }

        private static async Task<IReadOnlyList<string>> FindImuAsync(CancellationToken cancellationToken)
        {
            var connection = new IPConnection();
            var uids = new HashSet<string>(StringComparer.Ordinal);
            var sync = new object();
            bool daemonDisconnected = false;

            void OnEnumerate(IPConnection sender, string uid, string connectedUid, char position,
                short[] hardwareVersion, short[] firmwareVersion, int identifier, short eventType)
            {
                if (identifier != BrickIMUV2.DEVICE_IDENTIFIER || string.IsNullOrEmpty(uid)) return;

                lock (sync)
                {
                    if (eventType == IPConnection.ENUMERATION_TYPE_DISCONNECTED)
                        uids.Remove(uid);
                    else
                        uids.Add(uid);
                }
            }

            void OnDisconnected(IPConnection sender, short reason)
            {
                lock (sync)
                {
                    daemonDisconnected = true;
                    uids.Clear();
                }
            }

            connection.EnumerateCallback += OnEnumerate;
            connection.Disconnected += OnDisconnected;
            try
            {
                connection.SetAutoReconnect(false);
                connection.Connect("127.0.0.1", 4223);
                connection.Enumerate();
                await Task.Delay(CollectionWindowMilliseconds, cancellationToken).ConfigureAwait(false);

                lock (sync)
                {
                    if (daemonDisconnected) throw new InvalidOperationException("Prekinuta veza sa Brick Daemon.");
                    return Array.AsReadOnly(uids.OrderBy(uid => uid, StringComparer.Ordinal).ToArray());
                }
            }
            finally
            {
                connection.EnumerateCallback -= OnEnumerate;
                connection.Disconnected -= OnDisconnected;
                try { connection.Disconnect(); } catch (NotConnectedException) { }
            }
        }

        private static async Task<IReadOnlyList<NavigationPhidgetCandidate>> FindPhidgetsAsync(
            CancellationToken cancellationToken)
        {
            var candidates = new Dictionary<int, NavigationPhidgetCandidate>();
            var sync = new object();

            void RecordChannel(Phidget channel, bool present)
            {
                try
                {
                    var type = channel.ChannelClass;
                    if (type != ChannelClass.DCMotor && type != ChannelClass.Encoder) return;
                    // VINT devices inherit the hub serial, which is insufficient to select a motor.
                    if (!channel.IsLocal || channel.Channel != 0 || channel.DeviceClass == DeviceClass.VINT) return;

                    int serial = channel.DeviceSerialNumber;
                    if (serial <= 0) return;
                    string sku = channel.DeviceSKU;
                    int version = channel.DeviceVersion;
                    bool motorChannel = type == ChannelClass.DCMotor;

                    lock (sync)
                    {
                        candidates.TryGetValue(serial, out var previous);
                        bool hasMotor = motorChannel ? present : previous?.HasMotor == true;
                        bool hasEncoder = motorChannel ? previous?.HasEncoder == true : present;

                        if (hasMotor || hasEncoder)
                            candidates[serial] = new NavigationPhidgetCandidate(serial, hasMotor, hasEncoder, sku, version);
                        else
                            candidates.Remove(serial);
                    }
                }
                catch (PhidgetException)
                {
                    // A handle can become invalid during an unplug. Ignore that channel.
                }
            }

            void OnAttach(object sender, ManagerAttachEventArgs e) => RecordChannel(e.Channel, true);
            void OnDetach(object sender, ManagerDetachEventArgs e) => RecordChannel(e.Channel, false);

            using (var manager = new Manager())
            {
                manager.Attach += OnAttach;
                manager.Detach += OnDetach;
                try
                {
                    manager.Open();
                    await Task.Delay(CollectionWindowMilliseconds, cancellationToken).ConfigureAwait(false);

                    lock (sync)
                        return Array.AsReadOnly(candidates.Values.OrderBy(candidate => candidate.SerialNumber).ToArray());
                }
                finally
                {
                    manager.Attach -= OnAttach;
                    manager.Detach -= OnDetach;
                }
            }
        }

        private sealed class ProbeResult<T>
        {
            public IReadOnlyList<T> Candidates { get; }
            public string Error { get; }

            public ProbeResult(IReadOnlyList<T> candidates, string error)
            {
                Candidates = candidates;
                Error = error;
            }
        }
    }

    public sealed class NavigationUsbDiscoveryResult
    {
        public IReadOnlyList<string> ImuUids { get; }
        public IReadOnlyList<NavigationPhidgetCandidate> Phidgets { get; }
        public string ImuError { get; }
        public string PhidgetsError { get; }

        internal NavigationUsbDiscoveryResult(IReadOnlyList<string> imuUids,
            IReadOnlyList<NavigationPhidgetCandidate> phidgets, string imuError, string phidgetsError)
        {
            ImuUids = imuUids;
            Phidgets = phidgets;
            ImuError = imuError;
            PhidgetsError = phidgetsError;
        }
    }

    public sealed class NavigationPhidgetCandidate
    {
        public int SerialNumber { get; }
        public bool HasMotor { get; }
        public bool HasEncoder { get; }
        public string DeviceSku { get; }
        public int DeviceVersion { get; }

        internal NavigationPhidgetCandidate(int serialNumber, bool hasMotor, bool hasEncoder,
            string deviceSku, int deviceVersion)
        {
            SerialNumber = serialNumber;
            HasMotor = hasMotor;
            HasEncoder = hasEncoder;
            DeviceSku = deviceSku;
            DeviceVersion = deviceVersion;
        }
    }
}
