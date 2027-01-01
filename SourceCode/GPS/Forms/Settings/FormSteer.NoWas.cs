using AgOpenGPS.Hardware;
using AgOpenGPS.Hardware.CereaStyle;
using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AgOpenGPS
{
    public partial class FormSteer
    {
        private const byte InvertMotorBit = 4;
        private readonly NumericUpDown noWasMotorSerial = new NumericUpDown { Maximum = int.MaxValue };
        private readonly NumericUpDown noWasEncoderSerial = new NumericUpDown { Maximum = int.MaxValue };
        private readonly TextBox noWasImuUid = new TextBox();
        private readonly ComboBox noWasGyroAxis = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox noWasInvertGyro = new CheckBox { Text = "Obrni znak žiroskopa", AutoSize = true };
        private readonly CheckBox noWasInvertMotor = new CheckBox { Text = "Obrni smer motora", AutoSize = true };
        private readonly CheckBox noWasMotorEnabled = new CheckBox { Text = "Dozvoli izlaz motora", AutoSize = true };
        private readonly Button noWasSave = new Button { Text = "Sačuvaj", AutoSize = true };
        private readonly Button noWasUsbScan = new Button { Text = "Pronađi USB uređaje", AutoSize = true };
        private readonly Label noWasUsbStatus = new Label { AutoSize = true, Dock = DockStyle.Fill, Visible = false };
        private readonly Label noWasStatus = new Label { AutoSize = true, Dock = DockStyle.Fill };
        private readonly Label noWasSaveStatus = new Label { AutoSize = true, Dock = DockStyle.Fill };
        private TableLayoutPanel noWasDeviceSettings;
        private bool noWasUsbScanAttempted;
        private CancellationTokenSource noWasUsbScanCancellation;

        private void InitializeNoWasSettings()
        {
            tabSteer.SuspendLayout();
            tabSteer.Text = "Phidgets";
            tabSteer.ImageIndex = -1;
            tabSteer.BackgroundImage = null;
            foreach (Control control in tabSteer.Controls)
                control.Visible = false;

            var layout = new TableLayoutPanel
            {
                ColumnCount = 1,
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Font = new Font("Tahoma", 10.5f),
                Padding = new Padding(8, 4, 8, 4)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            noWasDeviceSettings = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = Padding.Empty
            };
            noWasDeviceSettings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            noWasDeviceSettings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));

            noWasGyroAxis.Items.AddRange(new object[] { "Izaberi osu", "X", "Y", "Z", "Auto (vertikala)" });
            AddDeviceRow("Phidgets motor #", noWasMotorSerial, 0);
            AddDeviceRow("Phidgets enkoder #", noWasEncoderSerial, 1);
            AddDeviceRow("UID IMU Brick-a", noWasImuUid, 2);
            AddDeviceRow("Osa žiroskopa", noWasGyroAxis, 3);
            noWasDeviceSettings.Controls.Add(noWasInvertGyro, 0, 4);
            noWasDeviceSettings.Controls.Add(noWasInvertMotor, 1, 4);
            noWasDeviceSettings.Controls.Add(noWasMotorEnabled, 0, 5);
            noWasDeviceSettings.Controls.Add(noWasSave, 1, 5);
            foreach (Control control in noWasDeviceSettings.Controls)
                control.Margin = new Padding(3, 1, 3, 1);
            noWasSave.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            noWasSave.Click += SaveNoWasSettings;
            noWasUsbScan.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            noWasUsbScan.Margin = noWasUsbStatus.Margin = new Padding(3, 1, 3, 1);
            noWasUsbScan.Click += async (sender, args) => await ScanNoWasUsbDevicesAsync();
            tabControl1.SelectedIndexChanged += ScanNoWasUsbOnTabEntry;
            Shown += ScanNoWasUsbOnTabEntry;
            FormClosed += (sender, args) => noWasUsbScanCancellation?.Cancel();

            var angleLimit = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top
            };
            angleLimit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            angleLimit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39));
            angleLimit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16));
            angleLimit.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            labelMaxSteerAngle.Visible = lblMaxSteerAngle.Visible = hsbarMaxSteerAngle.Visible = true;
            labelMaxSteerAngle.AutoSize = true;
            labelMaxSteerAngle.Anchor = AnchorStyles.Left;
            labelMaxSteerAngle.Font = layout.Font;
            labelMaxSteerAngle.TextAlign = ContentAlignment.MiddleLeft;
            hsbarMaxSteerAngle.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            hsbarMaxSteerAngle.Height = 24;
            lblMaxSteerAngle.Font = layout.Font;
            lblMaxSteerAngle.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            lblMaxSteerAngle.Height = 24;
            angleLimit.Controls.Add(labelMaxSteerAngle, 0, 0);
            angleLimit.Controls.Add(hsbarMaxSteerAngle, 1, 0);
            angleLimit.Controls.Add(lblMaxSteerAngle, 2, 0);

            layout.Controls.Add(noWasUsbScan, 0, 0);
            layout.Controls.Add(noWasDeviceSettings, 0, 1);
            layout.Controls.Add(noWasUsbStatus, 0, 2);
            layout.Controls.Add(new Label
            {
                Text = "Udesno je pozitivan signal. Za 1065 koristi fizički prekidač napajanja motora.",
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(3, 2, 3, 4)
            }, 0, 3);
            layout.Controls.Add(noWasSaveStatus, 0, 4);
            layout.Controls.Add(noWasStatus, 0, 5);
            layout.Controls.Add(angleLimit, 0, 6);
            noWasSaveStatus.Visible = false;
            tabSteer.Controls.Add(layout);
            tabSteer.ResumeLayout(true);

            tabSteerSettings.TabPages.Remove(tabConfig);
            tabSteerSettings.TabPages.Remove(tabSensors);
            panel1.Visible = false;
            btnSendSteerConfigPGN.Visible = false;
            labelSendAndSave.Visible = false;
            labelWizard.Text = "Phidgets";
            labelProportionalGain.Text = "Pojačanje skretanja";
            labelMaxLimit.Text = "Maks. izlaz motora";
            labelMinToMove.Text = "Min. izlaz motora";
            label12.Text = "Zad.";
            label11.Text = "Mer.";
            label13.Text = "Δ";
            lblSteerAngle.Font = lblSteerAngleActual.Font = lblError.Font =
                new Font("Tahoma", 11f, FontStyle.Bold);
        }

        private void AddDeviceRow(string text, Control field, int row)
        {
            var label = new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
            field.Dock = DockStyle.Fill;
            noWasDeviceSettings.Controls.Add(label, 0, row);
            noWasDeviceSettings.Controls.Add(field, 1, row);
        }

        internal void SelectPhidgetsSettings()
        {
            tabControl1.SelectedTab = tabSteer;
        }

        private async void ScanNoWasUsbOnTabEntry(object sender, EventArgs e)
        {
            if (Visible && tabControl1.SelectedTab == tabSteer && !noWasUsbScanAttempted)
                await ScanNoWasUsbDevicesAsync();
        }

        private async Task ScanNoWasUsbDevicesAsync()
        {
            if (noWasUsbScanCancellation != null || mf.isBtnAutoSteerOn)
                return;

            var cancellation = new CancellationTokenSource();
            noWasUsbScanCancellation = cancellation;
            noWasUsbScanAttempted = true;
            noWasUsbScan.Enabled = false;
            noWasUsbStatus.Text = "Tražim USB uređaje…";
            noWasUsbStatus.Visible = true;

            try
            {
                var result = await NavigationUsbDiscovery.ScanAsync(cancellation.Token);
                if (!cancellation.IsCancellationRequested && !IsDisposed && !Disposing)
                {
                    if (mf.isBtnAutoSteerOn)
                        noWasUsbStatus.Text = "Za pretragu uređaja isključi Autopilot.";
                    else
                        ShowDiscoveredNoWasUsbDevices(result);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (!cancellation.IsCancellationRequested && !IsDisposed && !Disposing)
                    noWasUsbStatus.Text = $"USB pretraga nije uspela. {ex.Message}";
            }
            finally
            {
                noWasUsbScanCancellation = null;
                cancellation.Dispose();
                if (!IsDisposed && !Disposing)
                    noWasUsbScan.Enabled = !mf.isBtnAutoSteerOn;
            }
        }

        private void ShowDiscoveredNoWasUsbDevices(NavigationUsbDiscoveryResult result)
        {
            var motors = result.Phidgets.Where(device => device.HasMotor && device.SerialNumber > 0)
                .Select(device => device.SerialNumber).Distinct().OrderBy(serial => serial).ToArray();
            var encoders = result.Phidgets.Where(device => device.HasEncoder && device.SerialNumber > 0)
                .Select(device => device.SerialNumber).Distinct().OrderBy(serial => serial).ToArray();
            var imuUids = result.ImuUids.Where(uid => !string.IsNullOrWhiteSpace(uid))
                .Distinct(StringComparer.Ordinal).OrderBy(uid => uid, StringComparer.Ordinal).ToArray();

            bool phidgetsScanSucceeded = string.IsNullOrEmpty(result.PhidgetsError);
            bool imuScanSucceeded = string.IsNullOrEmpty(result.ImuError);
            if (phidgetsScanSucceeded)
            {
                if (noWasMotorSerial.Value == 0 && motors.Length == 1)
                    noWasMotorSerial.Value = motors[0];
                if (noWasEncoderSerial.Value == 0 && encoders.Length == 1)
                    noWasEncoderSerial.Value = encoders[0];
            }
            if (imuScanSucceeded && imuUids.Length == 1)
            {
                if (string.IsNullOrWhiteSpace(noWasImuUid.Text)) noWasImuUid.Text = imuUids[0];
                if (noWasGyroAxis.SelectedIndex == 0 && noWasImuUid.Text == imuUids[0])
                    noWasGyroAxis.SelectedIndex = NoWasYawProjection.AutomaticAxis + 1;
            }

            string phidgetsStatus = phidgetsScanSucceeded
                ? DescribeUsbCandidates("Motor", motors.Select(serial => $"#{serial}").ToArray()) + " · " +
                  DescribeUsbCandidates("Enkoder", encoders.Select(serial => $"#{serial}").ToArray())
                : $"Greška pri pretrazi Phidgetsa. {result.PhidgetsError}";
            string imuStatus = imuScanSucceeded
                ? DescribeUsbCandidates("IMU", imuUids)
                : $"Greška pri pretrazi IMU-a. {result.ImuError}";
            noWasUsbStatus.Text = phidgetsStatus + " · " + imuStatus;
        }

        private static string DescribeUsbCandidates(string name, string[] ids)
        {
            if (ids.Length == 0)
                return name + " nije pronađen";
            if (ids.Length == 1)
                return name + " " + ids[0];
            return $"{name}, više uređaja ({string.Join(", ", ids)}). Izaberi ručno.";
        }

        private void LoadNoWasSettings()
        {
            var settings = Properties.Settings.Default;
            noWasMotorSerial.Value = Math.Max(0, settings.setAS_noWasMotorSerial);
            noWasEncoderSerial.Value = Math.Max(0, settings.setAS_noWasEncoderSerial);
            noWasImuUid.Text = settings.setAS_noWasImuUid;
            noWasGyroAxis.SelectedIndex = settings.setAS_noWasGyroAxis >= 0
                && settings.setAS_noWasGyroAxis <= NoWasYawProjection.AutomaticAxis
                ? settings.setAS_noWasGyroAxis + 1
                : 0;
            noWasInvertGyro.Checked = settings.setAS_noWasInvertGyro;
            noWasInvertMotor.Checked = (settings.setArdSteer_setting0 & InvertMotorBit) != 0;
            noWasMotorEnabled.Checked = settings.setAS_noWasMotorEnabled;
            noWasSaveStatus.Visible = false;
            UpdateNoWasStatus();
        }

        private void SaveNoWasSettings(object sender, EventArgs e)
        {
            if (mf.isBtnAutoSteerOn)
                return;

            if (string.IsNullOrWhiteSpace(RegistrySettings.vehicleFileName))
            {
                ShowNoWasSaveStatus("Izaberi ili sačuvaj profil vozila, pa sačuvaj Phidgets podešavanja.");
                return;
            }

            var motorSerial = (int)noWasMotorSerial.Value;
            var imuUid = noWasImuUid.Text.Trim();
            var gyroAxis = noWasGyroAxis.SelectedIndex - 1;
            if (noWasMotorEnabled.Checked && (motorSerial == 0 || imuUid.Length == 0 || gyroAxis < 0))
            {
                ShowNoWasSaveStatus("Za dozvolu motora unesi broj motora, UID IMU-a i osu žiroskopa.");
                return;
            }

            var settings = Properties.Settings.Default;
            settings.setAS_noWasMotorSerial = motorSerial;
            settings.setAS_noWasEncoderSerial = (int)noWasEncoderSerial.Value;
            settings.setAS_noWasImuUid = imuUid;
            settings.setAS_noWasGyroAxis = gyroAxis;
            settings.setAS_noWasInvertGyro = noWasInvertGyro.Checked;
            settings.setAS_noWasMotorEnabled = noWasMotorEnabled.Checked;
            settings.setArdSteer_setting0 = noWasInvertMotor.Checked
                ? (byte)(settings.setArdSteer_setting0 | InvertMotorBit)
                : (byte)(settings.setArdSteer_setting0 & ~InvertMotorBit);
            settings.Save();
            mf.ReloadNoWasDeviceSettings();
            UpdateNoWasStatus();
            noWasSaveStatus.Visible = false;
        }

        private void ShowNoWasSaveStatus(string message)
        {
            noWasSaveStatus.Text = message;
            noWasSaveStatus.Visible = true;
        }

        private void UpdateNoWasStatus()
        {
            lblSteerAngle.Text = FormatYawRate(mf.setAngVel);
            lblSteerAngleActual.Text = FormatYawRate(mf.actAngVel);
            lblError.Text = FormatYawRate(mf.setAngVel - mf.actAngVel);
            noWasDeviceSettings.Enabled = !mf.isBtnAutoSteerOn;
            noWasUsbScan.Enabled = !mf.isBtnAutoSteerOn && noWasUsbScanCancellation == null;
            noWasStatus.Text = IsFinite(mf.NoWasMotorCommand)
                ? $"{mf.NoWasStatus}\n{mf.NoWasYawStatus}\nIzlaz motora {mf.NoWasMotorCommand:P0}"
                : mf.NoWasStatus;
        }

        internal static string FormatYawRate(double rate)
        {
            return IsFinite(rate) ? $"{rate:N1}°/s" : "—";
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
