using Cognex.VisionPro;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// [CONNECT CAMERA] 탭: 카메라 4대 연결·확인 (화면이 칸 4개로 바뀌어 디자이너 없이 코드로 만든다)
    ///   왼쪽   : 4분할 칸 (CameraView). 칸 제목줄 더블클릭 / ⤢ = 확대, 다시 하면 4분할
    ///   오른쪽 : SEARCH / CONNECT ALL / TRIGGER ALL / File Mode
    /// 카메라 설정(시리얼, 영상 형식)은 칸의 SAVE 로 system.xml 에, 노출은 레시피 채널 설정에 저장한다.
    /// </summary>
    public class CameraPage : UserControl
    {
        private MultiVisionApp app;
        private RunCoordinator run;
        private readonly QuadPanel quad = new QuadPanel();
        private readonly CameraView[] views = new CameraView[4];

        private Button btnSearch;
        private Button btnConnectAll;
        private Button btnTriggerAll;
        private CheckBox chkFileMode;
        private bool updating;
        private bool busy;

        public CameraPage()
        {
            BackColor = Theme.Background;
            Padding = new Padding(10);
        }

        public void Init(MultiVisionApp visionApp, RunCoordinator coordinator)
        {
            app = visionApp;
            run = coordinator;

            // 오른쪽 버튼 영역
            Panel right = Ui.MakePanel();
            right.Dock = DockStyle.Right;
            right.Width = 280;

            int y = 16;
            Label title = Ui.MakeLabel("CAMERA", 11F, true);
            title.Bounds = new Rectangle(16, y, 240, 24);
            right.Controls.Add(title);
            y += 34;

            btnSearch = AddButton(right, "SEARCH", ref y);
            btnConnectAll = AddButton(right, "CONNECT ALL", ref y);
            btnTriggerAll = AddButton(right, "TRIGGER ALL", ref y);
            y += 16;

            chkFileMode = Ui.MakeCheckBox("File Mode (이미지 파일로 검사)");
            chkFileMode.Bounds = new Rectangle(16, y, 250, 30);
            right.Controls.Add(chkFileMode);
            y += 40;

            Label help = Ui.MakeLabel(
                "· SEARCH 후 칸마다 카메라를 고르고\n  CONNECT → 확인 → SAVE\n" +
                "· SAVE: 시리얼·영상 형식은 system.xml,\n  노출은 지금 레시피의 그 채널에 저장\n" +
                "· 같은 카메라를 두 칸에서 쓸 수 없음\n" +
                "· LIVE 는 한 번에 한 칸만\n" +
                "· File Mode: 칸마다 IMAGE / FOLDER\n" +
                "· 칸 제목줄 더블클릭 또는 ⤢ = 확대\n\n" +
                "장비 PC 에서는 QuickBuild / 다른 프로그램을\n먼저 종료하세요.\n카메라는 이 프로그램을 종료해야 해제됩니다.", 9F);
            help.Bounds = new Rectangle(16, y, 252, 300);
            help.TextAlign = ContentAlignment.TopLeft;
            right.Controls.Add(help);

            btnSearch.Click += btnSearch_Click;
            btnConnectAll.Click += btnConnectAll_Click;
            btnTriggerAll.Click += btnTriggerAll_Click;
            chkFileMode.CheckedChanged += chkFileMode_CheckedChanged;

            // 4분할 칸
            quad.Dock = DockStyle.Fill;
            for (int i = 0; i < 4; i++)
            {
                views[i] = new CameraView(app, app.Channels[i], this);
                views[i].ZoomRequested += index => quad.ToggleZoom(index);
                quad.SetCell(i + 1, views[i]);
            }

            Panel gap = new Panel();
            gap.Dock = DockStyle.Right;
            gap.Width = 10;
            gap.BackColor = Theme.Background;

            Controls.Add(quad);
            Controls.Add(gap);
            Controls.Add(right);

            app.ChannelChanged += index => Ui.Post(this, () => views[index - 1].RefreshView());
            app.RecipeChanged += OnRecipeChanged;
            app.SystemChanged += RefreshAll;
            app.RecipeSettingsChanged += RefreshAll;

            // 다른 탭으로 가면 LIVE 를 끈다 (RUN 검사와 카메라를 함께 쓰지 않게)
            VisibleChanged += (s, e) => { if (!Visible) StopAllLive(); };

            OnRecipeChanged();
        }

        private static Button AddButton(Panel parent, string text, ref int y)
        {
            Button button = Ui.MakeButton(text, Theme.Button, 12F);
            button.Bounds = new Rectangle(16, y, 248, 48);
            parent.Controls.Add(button);
            y += 56;
            return button;
        }

        private void OnRecipeChanged()
        {
            updating = true;
            chkFileMode.Checked = app.FileMode;
            updating = false;
            RefreshAll();
        }

        private void RefreshAll()
        {
            foreach (CameraView view in views) view.RefreshView();
            UpdateCommonButtons();
        }

        /// <summary>오른쪽 공통 버튼 (칸이 연결·LIVE 중이면 막음)</summary>
        public void UpdateCommonButtons()
        {
            bool anyLive = false;
            foreach (CameraView view in views)
            {
                if (view != null && view.IsLive) anyLive = true;
            }
            bool fileMode = app.FileMode;
            btnSearch.Enabled = !busy && !anyLive && !fileMode;
            btnConnectAll.Enabled = !busy && !anyLive && !fileMode;
            btnTriggerAll.Enabled = !busy && !anyLive && !fileMode;
            chkFileMode.Enabled = !busy && !anyLive;
        }

        private void SetBusy(bool value)
        {
            busy = value;
            Cursor = value ? Cursors.WaitCursor : Cursors.Default;
            UpdateCommonButtons();
        }

        /// <summary>CONNECT 확인 창 (칸 CONNECT, CONNECT ALL)</summary>
        public bool ConfirmConnect()
        {
            string message = "카메라에 연결합니다.\n\n" +
                             "장비 PC 에서는 QuickBuild / 생산 프로그램을 먼저 종료하세요.\n" +
                             "(같은 카메라를 두 프로그램이 동시에 쓰면 연결이 끊어질 수 있습니다)\n" +
                             "※ 카메라는 이 프로그램을 종료해야 해제됩니다.\n\n계속할까요?";
            return app.Confirm(message);
        }

        /// <summary>모든 칸 LIVE 끄기 (다른 칸 LIVE 시작, 탭 이동, 종료 때)</summary>
        public void StopAllLive()
        {
            foreach (CameraView view in views)
            {
                if (view != null) view.StopLive();
            }
        }

        /// <summary>MainForm 이 종료할 때 부른다</summary>
        public void StopLive()
        {
            StopAllLive();
        }

        #region 버튼

        private async void btnSearch_Click(object sender, EventArgs e)
        {
            string message = "카메라를 검색합니다.\n\n" +
                             "장비 PC 에서는 QuickBuild / 생산 프로그램을 먼저 종료하세요.\n" +
                             "※ 카메라는 이 프로그램을 종료해야 해제됩니다.\n\n계속할까요?";
            if (!app.Confirm(message)) return;

            SetBusy(true);
            List<CameraInfo> cameras;
            try
            {
                cameras = await Task.Run(() => app.FindCameras());
            }
            catch (Exception ex)
            {
                app.WriteLog("CAMERA: 검색 실패 - " + ex.Message, LogKind.Ng);
                return;
            }
            finally
            {
                SetBusy(false);
            }

            foreach (CameraView view in views) view.SetCameraList(cameras);
            app.WriteLog("CAMERA: " + cameras.Count + " 대 찾음");
        }

        /// <summary>
        /// CONNECT ALL: 사용하는 채널을 모두 연결 (칸에서 고른 카메라, 고르지 않았으면 저장된 카메라). 카메라 검색은 한 번만 한다.
        /// </summary>
        private async void btnConnectAll_Click(object sender, EventArgs e)
        {
            if (!ConfirmConnect()) return;

            List<int> indices = new List<int>();
            Dictionary<int, string> serials = new Dictionary<int, string>();
            List<string> skipped = new List<string>();
            foreach (CameraView view in views)
            {
                CameraChannel channel = app.Channel(view.Index);
                if (!channel.Settings.Enabled) continue;

                string selected = view.SelectedSerial();
                if (selected != null) serials[channel.Index] = selected;
                if (selected == null && string.IsNullOrEmpty(channel.Settings.Serial) && !channel.IsFake)
                {
                    skipped.Add(channel.Label);
                    continue;
                }
                indices.Add(channel.Index);
            }

            SetBusy(true);
            List<string> errors;
            try
            {
                errors = await Task.Run(() => app.ConnectChannels(indices, serials));
            }
            finally
            {
                SetBusy(false);
            }
            RefreshAll();

            if (skipped.Count > 0) errors.Add(string.Join(", ", skipped.ToArray()) + ": 카메라를 고르지 않음 (SEARCH 후 고르세요)");
            if (errors.Count > 0)
            {
                MessageBox.Show("연결하지 못한 채널이 있습니다:\n\n" + string.Join("\n", errors.ToArray()), "CONNECT ALL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>
        /// TRIGGER ALL: 연결된 채널을 동시에 1장씩 취득 (AUTO RUN 과 같은 방법). 검사는 하지 않는다.
        /// </summary>
        private async void btnTriggerAll_Click(object sender, EventArgs e)
        {
            List<CameraChannel> channels = new List<CameraChannel>();
            foreach (CameraChannel channel in app.Channels)
            {
                if (channel.Settings.Enabled && channel.IsConnected) channels.Add(channel);
            }
            if (channels.Count == 0)
            {
                MessageBox.Show("연결된 카메라가 없습니다.", "TRIGGER ALL");
                return;
            }

            SetBusy(true);
            List<CycleImage> images;
            try
            {
                images = await Task.Run(() => run.Trigger.AcquireCycle(channels, false));
            }
            finally
            {
                SetBusy(false);
            }

            foreach (CycleImage image in images)
            {
                if (image.Error != null) app.WriteLog(image.Index, "CAMERA: 취득 실패 - " + image.Error, LogKind.Ng);
                else views[image.Index - 1].ShowTriggeredImage(image.Image);
            }
        }

        private void chkFileMode_CheckedChanged(object sender, EventArgs e)
        {
            if (updating) return;
            app.FileMode = chkFileMode.Checked;
            app.WriteLog(chkFileMode.Checked ? "File Mode 켜짐 (4채널 모두 이미지 파일로 검사)" : "File Mode 꺼짐 (카메라로 검사)");
            RefreshAll();
        }

        #endregion
    }
}
