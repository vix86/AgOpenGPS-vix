using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AgLibrary.Logging;
using AgOpenGPS.Hardware;
using Tinkerforge;

namespace AgIO
{
    public partial class FormCommSetGPS
    {
        private readonly CancellationTokenSource deviceChecksCancellation = new CancellationTokenSource();
        private Label lblBrickCheck;
        private ListBox phidgetsDevices;
        private Button scanPhidgetsButton;

        private void AddDeviceChecks()
        {
            lblBrickCheck = AddDeviceCheck(groupBox6, "Check IMU Brick", "Auto detect", ReadBrickOrientation);

            phidgetsDevices = new ListBox
            {
                Bounds = new Rectangle(115, 58, 398, 63),
                Font = SystemFonts.MessageBoxFont,
                HorizontalScrollbar = true,
                IntegralHeight = false,
                AccessibleName = "Detected Phidgets motor and encoder channels"
            };
            scanPhidgetsButton = new Button
            {
                Text = "Check Phidgets",
                Bounds = new Rectangle(382, 27, 131, 25),
                Font = SystemFonts.MessageBoxFont,
                UseVisualStyleBackColor = true
            };
            groupBox3.Controls.Add(phidgetsDevices);
            groupBox3.Controls.Add(scanPhidgetsButton);
            Shown += ScanPhidgets;
            scanPhidgetsButton.Click += ScanPhidgets;
            FormClosed += (sender, args) =>
            {
                deviceChecksCancellation.Cancel();
                deviceChecksCancellation.Dispose();
            };
        }

        private async void ScanPhidgets(object sender, EventArgs e)
        {
            if (!scanPhidgetsButton.Enabled) return;

            scanPhidgetsButton.Enabled = false;
            phidgetsDevices.Items.Clear();
            phidgetsDevices.Items.Add("Scanning USB…");
            CancellationToken cancellationToken = deviceChecksCancellation.Token;
            try
            {
                var result = await NavigationUsbDiscovery.ScanAsync(cancellationToken);
                if (IsDisposed || cancellationToken.IsCancellationRequested) return;

                phidgetsDevices.Items.Clear();
                if (!string.IsNullOrEmpty(result.PhidgetsError))
                    phidgetsDevices.Items.Add(result.PhidgetsError);
                else if (result.Phidgets.Count == 0)
                    phidgetsDevices.Items.Add("No Phidgets motor or encoder channels detected.");
                else
                    foreach (NavigationPhidgetCandidate device in result.Phidgets)
                        phidgetsDevices.Items.Add(DescribePhidgetsDevice(device));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log.EventWriter("Phidgets scan failed: " + ex);
                if (!IsDisposed && !cancellationToken.IsCancellationRequested)
                {
                    phidgetsDevices.Items.Clear();
                    phidgetsDevices.Items.Add("Phidgets scan failed: " + ex.Message);
                }
            }
            finally
            {
                if (!IsDisposed && !cancellationToken.IsCancellationRequested) scanPhidgetsButton.Enabled = true;
            }
        }

        private static string DescribePhidgetsDevice(NavigationPhidgetCandidate device)
        {
            string channels = device.HasMotor && device.HasEncoder ? "Motor + Encoder"
                : device.HasMotor ? "Motor" : "Encoder";
            return $"#{device.SerialNumber}  ·  {device.DeviceSku} v{device.DeviceVersion}  ·  {channels}";
        }

        private Label AddDeviceCheck(GroupBox group, string caption, string initialStatus,
            Func<CancellationToken, Task<string>> readDevice)
        {
            var status = new Label
            {
                Text = initialStatus,
                Bounds = new Rectangle(284, 103, 234, 22),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Font = SystemFonts.MessageBoxFont
            };
            var button = new Button
            {
                Text = caption,
                Bounds = new Rectangle(115, 102, 163, 24),
                Font = SystemFonts.MessageBoxFont,
                UseVisualStyleBackColor = true
            };
            button.Click += async (sender, args) =>
            {
                button.Enabled = false;
                status.Text = "Reading…";
                CancellationToken token = deviceChecksCancellation.Token;
                try
                {
                    string result = await Task.Run(() => readDevice(token), token);
                    if (!IsDisposed) status.Text = result;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    Log.EventWriter(caption + " failed: " + ex);
                    if (!IsDisposed)
                    {
                        status.Text = "Read failed";
                        MessageBox.Show(this, ex.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    if (!IsDisposed) button.Enabled = true;
                }
            };
            group.Controls.Add(status);
            group.Controls.Add(button);
            return status;
        }

        private static async Task<string> ReadBrickOrientation(CancellationToken token)
        {
            string uid = await NavigationUsbDiscovery.FindSingleImuUidAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var connection = FormLoop.CreateBrickConnection();
            connection.Connect("127.0.0.1", 4223);
            try
            {
                var brick = new BrickIMUV2(uid, connection);
                brick.GetOrientation(out short heading, out short roll, out short pitch);
                return $"H {heading / 16.0:F1}°  R {roll / 16.0:F1}°  P {pitch / 16.0:F1}°";
            }
            finally
            {
                if (connection.GetConnectionState() != IPConnection.CONNECTION_STATE_DISCONNECTED)
                    connection.Disconnect();
            }
        }
    }
}
