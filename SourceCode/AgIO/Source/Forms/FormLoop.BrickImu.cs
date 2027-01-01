using System;
using System.Threading;
using System.Threading.Tasks;
using AgLibrary;
using AgLibrary.Logging;
using AgOpenGPS.Hardware;
using Tinkerforge;

namespace AgIO
{
    public partial class FormLoop
    {
        internal const string BrickImuName = "IMU Brick 2.0";
        private CancellationTokenSource brickImuRun;
        internal bool BrickImuSelected => brickImuRun != null;
        internal string BrickImuStatus { get; private set; } = "";

        internal static IPConnection CreateBrickConnection()
        {
            var connection = new IPConnection();
            connection.SetTimeout(750);
            connection.SetAutoReconnect(false);
            return connection;
        }

        internal async void StartBrickImu()
        {
            if (BrickImuSelected || spIMU.IsOpen) return;

            var run = new CancellationTokenSource();
            brickImuRun = run;
            BrickImuStatus = "Connecting…";
            try
            {
                var progress = new Progress<(short heading, short roll, short pitch)>(sample =>
                {
                    if (brickImuRun != run) return;
                    BrickImuStatus = $"H {sample.heading / 16.0:F1}°  R {sample.roll / 16.0:F1}°  P {sample.pitch / 16.0:F1}°";
                    lblIMUComm.Text = BrickImuName;
                    ReceiveIMUPort(BrickImuMessage.Sample(sample.heading, sample.roll, sample.pitch));
                });
                await Task.Run(() => ReadBrickImu(progress, run.Token));
            }
            catch (Exception ex)
            {
                if (brickImuRun == run)
                {
                    Log.EventWriter("IMU Brick stream failed: " + ex);
                    StopBrickImu();
                    BrickImuStatus = "Brick: " + ex.Message;
                }
            }
            finally
            {
                run.Dispose();
            }
        }

        internal void StopBrickImu()
        {
            var run = brickImuRun;
            if (run == null) return;

            brickImuRun = null;
            run.Cancel();
            BrickImuStatus = "";
            lblIMUComm.Text = "---";
            SendToLoopBackMessageAOG(BrickImuMessage.Disconnect());
        }

        private static async Task ReadBrickImu(IProgress<(short, short, short)> progress, CancellationToken token)
        {
            string uid = await NavigationUsbDiscovery.FindSingleImuUidAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var connection = CreateBrickConnection();
            connection.Connect("127.0.0.1", 4223);
            try
            {
                var brick = new BrickIMUV2(uid, connection);
                while (!token.IsCancellationRequested)
                {
                    brick.GetOrientation(out short heading, out short roll, out short pitch);
                    token.ThrowIfCancellationRequested();
                    progress.Report((heading, roll, pitch));
                    await Task.Delay(100, token).ConfigureAwait(false);
                }
            }
            finally
            {
                if (connection.GetConnectionState() != IPConnection.CONNECTION_STATE_DISCONNECTED)
                    connection.Disconnect();
            }
        }
    }
}
