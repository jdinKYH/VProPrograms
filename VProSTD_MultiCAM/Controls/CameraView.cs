using Cognex.VisionPro;
using Cognex.VisionPro.Display;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// CONNECT CAMERA 탭의 칸 하나 (채널 1개).
    ///   위   : CAMn 이름 / 연결 상태 / 확대 버튼 (제목줄 더블클릭 = 확대)
    ///   가운데: 취득·파일 이미지 확인 화면 (CogDisplay)
    ///   아래 : 카메라 선택 / CONNECT / TRIGGER / LIVE / 노출 / SAVE, File Mode 이미지 (IMAGE / FOLDER)
    /// 카메라 동작은 작업 스레드에서 하고(await), 화면은 화면 스레드에서만 바꾼다.
    /// </summary>
    public class CameraView : UserControl
    {
        private readonly MultiVisionApp app;
        private readonly CameraChannel channel;
        private readonly CameraPage page;

        private readonly Panel header = new Panel();
        private readonly Label lblTitle;
        private readonly Label lblState;
        private readonly Button btnZoom;
        private readonly Panel panelDisplay = new Panel();
        private CogDisplay display;

        private readonly ComboBox comboCamera = new ComboBox();
        private readonly Button btnConnect;
        private readonly Button btnTrigger;
        private readonly Button btnLive;
        private readonly NumericUpDown numExposure = new NumericUpDown();
        private readonly Button btnSave;
        private readonly Button btnImage;
        private readonly Button btnFolder;
        private readonly Label lblFile;

        private bool updating;     // 코드에서 값을 바꾸는 중에는 노출 변경 이벤트를 무시
        private bool busy;         // 연결·취득 중 (버튼 막기)
        private bool live;

        /// <summary>제목줄 더블클릭 / 확대 버튼</summary>
        public event Action<int> ZoomRequested;

        public CameraView(MultiVisionApp app, CameraChannel channel, CameraPage page)
        {
            this.app = app;
            this.channel = channel;
            this.page = page;
            BackColor = Theme.Panel;
            Font = new Font(Ui.FontName, 9.5F);

            // ----- 위: 제목줄 -----
            header.Dock = DockStyle.Top;
            header.Height = 32;
            header.BackColor = Theme.Input;
            lblTitle = Ui.MakeLabel("", 11F, true);
            lblTitle.ForeColor = Theme.Text;
            lblTitle.Bounds = new Rectangle(8, 0, 260, 32);
            lblState = Ui.MakeLabel("", 9.5F);
            lblState.Bounds = new Rectangle(270, 0, 400, 32);
            lblState.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            btnZoom = Ui.MakeButton("⤢", Theme.Button, 11F);
            btnZoom.Size = new Size(36, 26);
            btnZoom.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnZoom.Click += (s, e) => RaiseZoom();
            header.Controls.Add(lblTitle);
            header.Controls.Add(lblState);
            header.Controls.Add(btnZoom);
            header.Resize += (s, e) =>
            {
                btnZoom.Location = new Point(header.Width - btnZoom.Width - 4, 3);
                lblState.Width = Math.Max(50, btnZoom.Left - lblState.Left - 4);
            };
            header.DoubleClick += (s, e) => RaiseZoom();
            lblTitle.DoubleClick += (s, e) => RaiseZoom();
            lblState.DoubleClick += (s, e) => RaiseZoom();

            // ----- 아래: 버튼 줄 2개 -----
            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 76;
            bottom.BackColor = Theme.Panel;

            int x = 6;
            comboCamera.DropDownStyle = ComboBoxStyle.DropDownList;
            comboCamera.BackColor = Theme.Input;
            comboCamera.ForeColor = Theme.Text;
            comboCamera.FlatStyle = FlatStyle.Flat;
            comboCamera.Bounds = new Rectangle(x, 8, 200, 26);
            x += 206;
            btnConnect = AddButton(bottom, "CONNECT", ref x, 84, 6);
            btnTrigger = AddButton(bottom, "TRIGGER", ref x, 84, 6);
            btnLive = AddButton(bottom, "LIVE OFF", ref x, 84, 6);
            Label lblExposure = Ui.MakeLabel("노출 ms", 9F);
            lblExposure.Bounds = new Rectangle(x, 6, 52, 30);
            x += 52;
            numExposure.DecimalPlaces = 2;
            numExposure.Minimum = 0.01M;
            numExposure.Maximum = 10000M;
            numExposure.Increment = 0.5M;
            numExposure.BackColor = Theme.Input;
            numExposure.ForeColor = Theme.Text;
            numExposure.Bounds = new Rectangle(x, 9, 78, 26);
            x += 84;
            btnSave = AddButton(bottom, "SAVE", ref x, 70, 6);
            bottom.Controls.Add(comboCamera);
            bottom.Controls.Add(lblExposure);
            bottom.Controls.Add(numExposure);

            x = 6;
            btnImage = AddButton(bottom, "IMAGE", ref x, 84, 42);
            btnFolder = AddButton(bottom, "FOLDER", ref x, 84, 42);
            lblFile = Ui.MakeLabel("", 9F);
            lblFile.Bounds = new Rectangle(x, 40, 500, 32);
            lblFile.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            lblFile.AutoEllipsis = true;
            bottom.Controls.Add(lblFile);

            btnConnect.Click += btnConnect_Click;
            btnTrigger.Click += btnTrigger_Click;
            btnLive.Click += (s, e) => { if (live) StopLive(); else StartLive(); };
            btnSave.Click += btnSave_Click;
            btnImage.Click += btnImage_Click;
            btnFolder.Click += btnFolder_Click;
            numExposure.ValueChanged += numExposure_ValueChanged;

            // ----- 가운데: 이미지 화면 (Cognex 컨트롤이라 코드로 넣음) -----
            panelDisplay.Dock = DockStyle.Fill;
            panelDisplay.BackColor = Theme.Display;
            display = new CogDisplay();
            display.Dock = DockStyle.Fill;
            panelDisplay.Controls.Add(display);

            Controls.Add(panelDisplay);
            Controls.Add(bottom);
            Controls.Add(header);

            RefreshView();
        }

        private static Button AddButton(Panel parent, string text, ref int x, int width, int y)
        {
            Button button = Ui.MakeButton(text, Theme.Button, 9F);
            button.Bounds = new Rectangle(x, y, width, 30);
            parent.Controls.Add(button);
            x += width + 6;
            return button;
        }

        private void RaiseZoom()
        {
            if (ZoomRequested != null) ZoomRequested(channel.Index);
        }

        public int Index
        {
            get { return channel.Index; }
        }

        public bool IsLive
        {
            get { return live; }
        }

        #region 표시

        /// <summary>
        /// 제목·상태·노출·버튼을 지금 상태로 바꾼다 (연결 바뀜, 레시피 바뀜, File Mode 바뀜 때).
        /// </summary>
        public void RefreshView()
        {
            if (!channel.IsConnected) StopLive();

            lblTitle.Text = channel.Label + (channel.DisplayName != channel.Label ? "  " + channel.DisplayName : "");

            Color stateColor = Theme.SubText;
            string state;
            if (!channel.Settings.Enabled) state = "사용 안 함 (SYSTEM 탭)";
            else if (channel.IsConnected)
            {
                state = "● " + channel.Camera.CameraName;
                stateColor = Theme.OkText;
            }
            else if (!string.IsNullOrEmpty(channel.Settings.Serial)) state = "연결 안 됨 (저장: " + channel.Settings.Serial + ")";
            else if (channel.IsFake) state = "연결 안 됨 (시험 카메라)";
            else state = "연결 안 됨 (저장된 카메라 없음)";
            if (!channel.Recipe.Use) state += "  · 레시피에서 사용 안 함";
            lblState.Text = state;
            lblState.ForeColor = stateColor;

            updating = true;
            if (channel.IsConnected) ShowExposure(channel.Camera.Exposure);
            else ShowExposure(channel.Recipe.ExposureMs > 0 ? (double?)channel.Recipe.ExposureMs : null);
            updating = false;

            string path = channel.Files.SourcePath;
            lblFile.Text = string.IsNullOrEmpty(path) ? "(이미지 없음)" : path + "  (" + channel.Files.FileCount + " 개)";

            UpdateButtons();
        }

        private void ShowExposure(double? exposure)
        {
            if (exposure == null)
            {
                numExposure.Text = "";
                return;
            }
            decimal value = (decimal)exposure.Value;
            if (value < numExposure.Minimum) value = numExposure.Minimum;
            if (value > numExposure.Maximum) value = numExposure.Maximum;
            numExposure.Value = value;
            numExposure.Text = value.ToString("0.00");
        }

        public void UpdateButtons()
        {
            bool enabled = channel.Settings.Enabled;
            bool fileMode = app.FileMode;
            bool connected = channel.IsConnected;
            bool free = enabled && !busy && !live;

            comboCamera.Enabled = free && !fileMode && !channel.IsFake;
            btnConnect.Enabled = free && !fileMode;
            btnTrigger.Enabled = free && !fileMode && connected;
            btnLive.Enabled = enabled && !busy && !fileMode && connected;
            numExposure.Enabled = enabled && !busy && !fileMode && connected && channel.Camera.Exposure != null;
            btnSave.Enabled = free && !fileMode && connected;
            btnImage.Enabled = enabled && !busy && fileMode;
            btnFolder.Enabled = enabled && !busy && fileMode;
        }

        private void ShowImage(ICogImage image, bool fit)
        {
            display.Image = image;
            if (fit) display.Fit(false);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            Cursor = value ? Cursors.WaitCursor : Cursors.Default;
            UpdateButtons();
            page.UpdateCommonButtons();
        }

        #endregion

        #region 카메라 선택 (SEARCH 결과)

        /// <summary>
        /// SEARCH 로 찾은 카메라 목록을 넣는다. 저장된 카메라가 있으면 그것을, 없으면 비워 둔다
        /// (채널 번호가 바뀌지 않도록 첫 번째 카메라를 자동으로 고르지 않음).
        /// </summary>
        public void SetCameraList(List<CameraInfo> cameras)
        {
            string keep = SelectedSerial() ?? channel.Settings.Serial;
            comboCamera.Items.Clear();
            comboCamera.Items.Add("(선택 안 함)");
            comboCamera.SelectedIndex = 0;
            foreach (CameraInfo camera in cameras)
            {
                comboCamera.Items.Add(camera);
                if (string.Equals(camera.Serial, keep, StringComparison.OrdinalIgnoreCase)) comboCamera.SelectedItem = camera;
            }
        }

        /// <summary>고른 카메라 시리얼 (고르지 않았으면 null)</summary>
        public string SelectedSerial()
        {
            CameraInfo camera = comboCamera.SelectedItem as CameraInfo;
            return camera != null ? camera.Serial : null;
        }

        #endregion

        #region 버튼

        /// <summary>
        /// CONNECT: 고른 카메라 (고르지 않았으면 저장된 카메라). 확인 창은 CameraPage 가 띄운다.
        /// </summary>
        private async void btnConnect_Click(object sender, EventArgs e)
        {
            if (!page.ConfirmConnect()) return;
            await ConnectAsync();
        }

        /// <summary>연결 (CONNECT ALL 에서도 부름). 실패는 창으로 알린다.</summary>
        public async Task ConnectAsync()
        {
            Dictionary<int, string> serials = new Dictionary<int, string>();
            string selected = SelectedSerial();
            if (selected != null) serials[channel.Index] = selected;

            if (selected == null && string.IsNullOrEmpty(channel.Settings.Serial) && !channel.IsFake)
            {
                MessageBox.Show(channel.Label + ": SEARCH 후 카메라를 고르세요.", "CONNECT", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            SetBusy(true);
            List<string> errors;
            try
            {
                errors = await Task.Run(() => app.ConnectChannels(new[] { channel.Index }, serials));
            }
            finally
            {
                SetBusy(false);
            }
            RefreshView();
            if (errors.Count > 0)
            {
                MessageBox.Show("카메라에 연결할 수 없습니다:\n" + string.Join("\n", errors.ToArray()), "CONNECT", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void btnTrigger_Click(object sender, EventArgs e)
        {
            if (live || busy) return;
            SetBusy(true);
            try
            {
                ICogImage image = await Task.Run(() => channel.GrabOnly());
                ShowTriggeredImage(image);
            }
            catch (Exception ex)
            {
                app.WriteLog(channel.Index, "CAMERA: 취득 실패 - " + ex.Message, LogKind.Ng);
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>
        /// 취득한 이미지 보여 주기 + Job 입력에 넣기 (RECIPE 탭 편집 화면에서 바로 실행해 볼 수 있게). TRIGGER ALL 에서도 부름.
        /// </summary>
        public void ShowTriggeredImage(ICogImage image)
        {
            ShowImage(image, true);
            string error = channel.SetJobInputImage(image);
            if (error != null) app.WriteLog(channel.Index, "RECIPE: 입력 이미지를 넣을 수 없습니다 - " + error, LogKind.Warning);
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            try
            {
                double? exposure = app.SaveCameraSettings(channel.Index);
                string exposureText = exposure != null
                    ? "노출 " + exposure.Value + " ms → 레시피 '" + app.RecipeName + "' " + channel.Label + " 에 저장"
                    : "노출은 저장하지 않았습니다 (불러온 레시피가 없음)";
                MessageBox.Show(channel.Label + " 카메라 설정을 저장했습니다.\n" + channel.Camera.CameraName + "\n" + channel.Camera.VideoFormat +
                                "\n\n" + exposureText, "SAVE CAMERA", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("저장할 수 없습니다:\n" + ex.Message, "SAVE CAMERA", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            RefreshView();
        }

        private void numExposure_ValueChanged(object sender, EventArgs e)
        {
            if (updating || !channel.IsConnected) return;
            try
            {
                app.SetExposure(channel.Index, (double)numExposure.Value);
            }
            catch (Exception ex)
            {
                app.WriteLog(channel.Index, "CAMERA: 노출 변경 실패 - " + ex.Message, LogKind.Warning);
            }
        }

        #endregion

        #region LIVE

        // LIVE 는 한 번에 한 칸만 (CameraPage 가 다른 칸 LIVE 를 끈다). 작업 스레드에서 1장씩 취득해서 보여 준다.
        private async void StartLive()
        {
            if (live || busy || !channel.IsConnected || app.FileMode) return;
            page.StopAllLive();

            live = true;
            btnLive.Text = "LIVE ON";
            btnLive.BackColor = Theme.Blue;
            app.WriteLog(channel.Index, "CAMERA: Live ON");
            UpdateButtons();
            page.UpdateCommonButtons();

            bool first = true;
            while (live)
            {
                try
                {
                    ICogImage image = await Task.Run(() => channel.GrabOnly());
                    if (!live) break;
                    ShowImage(image, first);   // 첫 장만 화면에 맞추고, 그 뒤로는 사용자가 확대한 상태 유지
                    first = false;
                }
                catch (Exception ex)
                {
                    app.WriteLog(channel.Index, "CAMERA: Live 취득 실패 - " + ex.Message, LogKind.Ng);
                    break;
                }
            }
            StopLive();
        }

        /// <summary>LIVE 끄기 (탭 이동, 연결 끊김, 종료 때도 부름). 꺼져 있으면 아무것도 안 함.</summary>
        public void StopLive()
        {
            if (!live) return;
            live = false;
            btnLive.Text = "LIVE OFF";
            btnLive.BackColor = Theme.Button;
            app.WriteLog(channel.Index, "CAMERA: Live OFF");
            UpdateButtons();
            page.UpdateCommonButtons();
        }

        #endregion

        #region File Mode 이미지

        private void btnImage_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = channel.Label + " 검사할 이미지 파일 선택";
                dialog.Filter = "Image Files|*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff;*.idb;*.cdb|All Files (*.*)|*.*";
                if (dialog.ShowDialog() != DialogResult.OK) return;

                FileImageSource files = new FileImageSource();
                files.SetSingleFile(dialog.FileName);
                channel.Files = files;
                app.WriteLog(channel.Index, "FILE: 이미지 1장 - " + dialog.FileName);
            }
            ShowFirstImage();
        }

        private void btnFolder_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = channel.Label + " 검사할 이미지 폴더 선택";
                if (!string.IsNullOrEmpty(channel.Files.SourcePath)) dialog.SelectedPath = channel.Files.SourcePath;
                if (dialog.ShowDialog() != DialogResult.OK) return;

                FileImageSource files = new FileImageSource();
                files.SetFolder(dialog.SelectedPath);
                channel.Files = files;
                app.WriteLog(channel.Index, "FILE: 이미지 폴더 - " + dialog.SelectedPath + " (" + files.FileCount + " 개 파일)");
            }
            ShowFirstImage();
        }

        /// <summary>
        /// 고른 파일/폴더의 첫 이미지를 미리 보여 주고 Job 입력에도 넣는다 (읽은 뒤 처음으로 되돌림).
        /// </summary>
        private void ShowFirstImage()
        {
            RefreshView();
            if (channel.Files.FileCount == 0) return;
            try
            {
                string name;
                ICogImage image = channel.NextFileImage(out name);
                ShowTriggeredImage(image);
            }
            catch (Exception ex)
            {
                app.WriteLog(channel.Index, "FILE: 이미지를 읽을 수 없습니다 - " + ex.Message, LogKind.Warning);
            }
            channel.Files.Rewind();
        }

        #endregion
    }
}
