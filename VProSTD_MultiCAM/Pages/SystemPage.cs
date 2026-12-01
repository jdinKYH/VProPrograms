using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// [SYSTEM] 탭: 프로그램 공통 설정 (실행 파일 옆 system.xml). 디자이너 없이 코드로 만든다.
    ///   폴더 경로 5개 / 이미지 저장 / 실행 설정 / 채널 표 (이름·사용·PixelX·PixelY·제한 시간·패킷 크기) / LOAD / SAVE
    /// 카메라 시리얼·영상 형식은 CONNECT CAMERA 탭 SAVE 로 정한다 (여기서는 보기만).
    /// </summary>
    public class SystemPage : UserControl
    {
        private MultiVisionApp app;

        private readonly TextBox[] pathBoxes = new TextBox[5];
        private RadioButton rdoBmp;
        private RadioButton rdoJpg;
        private CheckBox chkOriginSave;
        private CheckBox chkOriginNgOnly;
        private CheckBox chkResultSave;
        private CheckBox chkResultNgOnly;
        private CheckBox chkAutoConnect;
        private CheckBox chkParallel;
        private NumericUpDown numMaxErrors;
        private NumericUpDown numTimeout;
        private DataGridView gridChannels;

        private static readonly string[] PathNames = { "Base Path", "System Path", "Recipe Path", "Log Path", "Result Path" };
        private const string SettingsFilter = "System Settings (*.xml)|*.xml|All Files (*.*)|*.*";

        public SystemPage()
        {
            BackColor = Theme.Background;
            Padding = new Padding(10);
            AutoScroll = true;
        }

        public void Init(MultiVisionApp visionApp)
        {
            app = visionApp;
            BuildControls();
            ShowSettings(app.System);
        }

        #region 화면 만들기

        private void BuildControls()
        {
            // ----- 왼쪽: 경로, 이미지 저장, 실행 -----
            Panel left = Ui.MakePanel();
            left.Bounds = new Rectangle(10, 10, 900, 860);

            int y = 12;
            left.Controls.Add(Title("FOLDER", 12, y));
            y += 32;
            for (int i = 0; i < 5; i++)
            {
                Label label = Ui.MakeLabel(PathNames[i], 10F);
                label.Bounds = new Rectangle(16, y, 120, 30);
                TextBox box = Ui.MakeTextBox();
                box.Bounds = new Rectangle(140, y + 2, 680, 26);
                Button browse = Ui.MakeButton("...", Theme.Button, 10F);
                browse.Bounds = new Rectangle(828, y, 56, 30);
                TextBox target = box;
                browse.Click += (s, e) => SelectFolder(target);
                left.Controls.Add(label);
                left.Controls.Add(box);
                left.Controls.Add(browse);
                pathBoxes[i] = box;
                y += 38;
            }

            y += 16;
            left.Controls.Add(Title("IMAGE SAVE", 12, y));
            y += 32;
            rdoBmp = new RadioButton();
            rdoBmp.Text = "BMP";
            rdoJpg = new RadioButton();
            rdoJpg.Text = "JPG";
            foreach (RadioButton radio in new[] { rdoBmp, rdoJpg })
            {
                radio.ForeColor = Theme.Text;
                radio.Font = new Font(Ui.FontName, 10F);
            }
            rdoBmp.Bounds = new Rectangle(16, y, 90, 28);
            rdoJpg.Bounds = new Rectangle(110, y, 90, 28);
            left.Controls.Add(rdoBmp);
            left.Controls.Add(rdoJpg);
            y += 34;
            chkOriginSave = Check(left, "Origin Save (원본 이미지)", 16, y, 260);
            chkOriginNgOnly = Check(left, "NG 만 (오류 포함)", 290, y, 200);
            y += 32;
            chkResultSave = Check(left, "Result Save (검사 그래픽 화면)", 16, y, 260);
            chkResultNgOnly = Check(left, "NG 만 (오류 포함)", 290, y, 200);
            y += 30;
            Label saveHelp = Ui.MakeLabel("결과 화면 그림은 화면에서 만들어서 1장에 수십 ms 걸립니다. 사이클이 느리면 'NG 만' 을 켜세요.", 9F);
            saveHelp.Bounds = new Rectangle(16, y, 860, 24);
            left.Controls.Add(saveHelp);

            y += 40;
            left.Controls.Add(Title("RUN", 12, y));
            y += 32;
            chkAutoConnect = Check(left, "시작할 때 저장된 카메라 자동 연결", 16, y, 400);
            y += 32;
            chkParallel = Check(left, "AUTO RUN 4채널 검사를 동시에 (끄면 차례로)", 16, y, 400);
            y += 36;
            numMaxErrors = Number(left, "연속 오류 정지 (회, 0 = 안 함)", 16, y, 0, 100);
            y += 36;
            numTimeout = Number(left, "응답 없음 제한 시간 (ms, 한 회차)", 16, y, 1000, 600000);
            numTimeout.Increment = 1000;
            y += 50;

            Button btnLoad = Ui.MakeButton("LOAD", Theme.Button, 12F);
            btnLoad.Bounds = new Rectangle(16, y, 200, 50);
            Button btnSave = Ui.MakeButton("SAVE", Theme.Blue, 12F);
            btnSave.Bounds = new Rectangle(226, y, 200, 50);
            btnLoad.Click += btnLoad_Click;
            btnSave.Click += btnSave_Click;
            left.Controls.Add(btnLoad);
            left.Controls.Add(btnSave);

            // ----- 오른쪽: 채널 표 -----
            Panel right = Ui.MakePanel();
            right.Bounds = new Rectangle(920, 10, 960, 420);
            right.Controls.Add(Title("CHANNEL (카메라 4대)", 12, 12));

            gridChannels = Ui.MakeGrid();
            gridChannels.ReadOnly = false;
            gridChannels.SelectionMode = DataGridViewSelectionMode.CellSelect;
            gridChannels.Bounds = new Rectangle(12, 44, 936, 160);
            gridChannels.Columns.Add(TextColumn("CAM", "CAM", true, 50));
            gridChannels.Columns.Add(TextColumn("Name", "이름", false, 120));
            DataGridViewCheckBoxColumn enabled = new DataGridViewCheckBoxColumn();
            enabled.Name = "Enabled";
            enabled.HeaderText = "사용";
            enabled.FillWeight = 45;
            gridChannels.Columns.Add(enabled);
            gridChannels.Columns.Add(TextColumn("PixelX", "PixelX (mm)", false, 90));
            gridChannels.Columns.Add(TextColumn("PixelY", "PixelY (mm)", false, 90));
            gridChannels.Columns.Add(TextColumn("Timeout", "제한 ms", false, 70));
            gridChannels.Columns.Add(TextColumn("Packet", "Packet", false, 70));
            gridChannels.Columns.Add(TextColumn("Type", "종류", true, 90));
            gridChannels.Columns.Add(TextColumn("Serial", "시리얼 (CONNECT CAMERA 탭)", true, 170));
            right.Controls.Add(gridChannels);

            Label channelHelp = Ui.MakeLabel(
                "· 사용: 장비에 이 카메라가 있는지. 끄면 연결·검사에서 뺍니다 (제품별로 빼려면 RECIPE 탭 '사용')\n" +
                "· PixelX / PixelY: mm/pixel. ToolBlock 에 PixelX / PixelY 입력이 있으면 그 채널 값을 넣어 줍니다\n" +
                "· 제한 ms: 1장 취득 제한 시간 (다음 연결부터)   · Packet: GigE 패킷 크기, 0 = 카메라가 정한 값 (다음 연결부터)\n" +
                "· 시리얼·영상 형식은 CONNECT CAMERA 탭에서 SAVE 하면 저장됩니다", 9F);
            channelHelp.Bounds = new Rectangle(12, 212, 936, 96);
            channelHelp.TextAlign = ContentAlignment.TopLeft;
            right.Controls.Add(channelHelp);

            Controls.Add(left);
            Controls.Add(right);
        }

        private static Label Title(string text, int x, int y)
        {
            Label label = Ui.MakeLabel(text, 11F, true);
            label.ForeColor = Theme.Text;
            label.Bounds = new Rectangle(x, y, 600, 26);
            return label;
        }

        private static CheckBox Check(Panel parent, string text, int x, int y, int width)
        {
            CheckBox box = Ui.MakeCheckBox(text);
            box.Bounds = new Rectangle(x, y, width, 28);
            parent.Controls.Add(box);
            return box;
        }

        private static NumericUpDown Number(Panel parent, string text, int x, int y, int min, int max)
        {
            Label label = Ui.MakeLabel(text, 10F);
            label.Bounds = new Rectangle(x, y, 260, 30);
            NumericUpDown number = new NumericUpDown();
            number.Minimum = min;
            number.Maximum = max;
            number.BackColor = Theme.Input;
            number.ForeColor = Theme.Text;
            number.Bounds = new Rectangle(x + 270, y + 2, 120, 26);
            parent.Controls.Add(label);
            parent.Controls.Add(number);
            return number;
        }

        private static DataGridViewTextBoxColumn TextColumn(string name, string header, bool readOnly, int weight)
        {
            DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn();
            column.Name = name;
            column.HeaderText = header;
            column.ReadOnly = readOnly;
            column.FillWeight = weight;
            if (readOnly) column.DefaultCellStyle.ForeColor = Theme.SubText;
            return column;
        }

        #endregion

        #region 설정 ↔ 화면

        private void ShowSettings(SystemSettings s)
        {
            pathBoxes[0].Text = s.BasePath;
            pathBoxes[1].Text = s.SystemPath;
            pathBoxes[2].Text = s.RecipePath;
            pathBoxes[3].Text = s.LogPath;
            pathBoxes[4].Text = s.ResultPath;

            rdoJpg.Checked = s.SaveAsJpg;
            rdoBmp.Checked = !s.SaveAsJpg;
            chkOriginSave.Checked = s.OriginSave;
            chkOriginNgOnly.Checked = s.OriginNgOnly;
            chkResultSave.Checked = s.ResultSave;
            chkResultNgOnly.Checked = s.ResultNgOnly;

            chkAutoConnect.Checked = s.AutoConnect;
            chkParallel.Checked = s.ParallelInspect;
            numMaxErrors.Value = Clamp(s.MaxConsecutiveErrors, numMaxErrors);
            numTimeout.Value = Clamp(s.ChannelResponseTimeoutMs, numTimeout);

            s.EnsureChannels();
            gridChannels.Rows.Clear();
            foreach (ChannelSettings c in s.Channels)
            {
                gridChannels.Rows.Add("CAM" + c.Index, c.Name, c.Enabled,
                    c.PixelX.ToString(CultureInfo.InvariantCulture), c.PixelY.ToString(CultureInfo.InvariantCulture),
                    c.TimeoutMs.ToString(), c.PacketSize.ToString(), c.Type, c.Serial);
            }
            gridChannels.ClearSelection();
        }

        private static decimal Clamp(int value, NumericUpDown number)
        {
            decimal v = value;
            if (v < number.Minimum) v = number.Minimum;
            if (v > number.Maximum) v = number.Maximum;
            return v;
        }

        /// <summary>
        /// 채널 표 값 읽기 (숫자 확인). 문제가 있으면 오류 메시지, 없으면 null. 읽은 값은 values 에.
        /// </summary>
        private string ReadChannelRows(out object[][] values)
        {
            gridChannels.EndEdit();
            values = new object[gridChannels.Rows.Count][];
            for (int i = 0; i < gridChannels.Rows.Count; i++)
            {
                DataGridViewRow row = gridChannels.Rows[i];
                double pixelX;
                double pixelY;
                int timeout;
                int packet;
                if (!double.TryParse(Cell(row, "PixelX"), NumberStyles.Float, CultureInfo.InvariantCulture, out pixelX) || pixelX <= 0 ||
                    !double.TryParse(Cell(row, "PixelY"), NumberStyles.Float, CultureInfo.InvariantCulture, out pixelY) || pixelY <= 0)
                {
                    return "CAM" + (i + 1) + ": PixelX / PixelY 에는 0 보다 큰 숫자를 넣으세요. (예: 0.0125)";
                }
                if (!int.TryParse(Cell(row, "Timeout"), out timeout) || timeout <= 0) return "CAM" + (i + 1) + ": 제한 ms 에는 0 보다 큰 정수를 넣으세요.";
                if (!int.TryParse(Cell(row, "Packet"), out packet) || packet < 0) return "CAM" + (i + 1) + ": Packet 에는 0 이상 정수를 넣으세요.";

                bool enabled = row.Cells["Enabled"].Value is bool && (bool)row.Cells["Enabled"].Value;
                values[i] = new object[] { Cell(row, "Name").Trim(), enabled, pixelX, pixelY, timeout, packet };
            }
            return null;
        }

        private static string Cell(DataGridViewRow row, string column)
        {
            object value = row.Cells[column].Value;
            return value == null ? "" : value.ToString();
        }

        #endregion

        #region 버튼

        private string SystemFolder()
        {
            string folder = pathBoxes[1].Text.Trim();
            if (!Directory.Exists(folder)) folder = app.System.SystemPath;
            if (!Directory.Exists(folder)) folder = Application.StartupPath;
            return folder;
        }

        /// <summary>
        /// LOAD: 설정 파일을 골라 화면에 읽어 온다 (화면에만, 적용하려면 SAVE). 시리얼은 읽지 않는다.
        /// </summary>
        private void btnLoad_Click(object sender, EventArgs e)
        {
            string path;
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "불러올 설정 파일 선택";
                dialog.Filter = SettingsFilter;
                dialog.InitialDirectory = SystemFolder();
                if (dialog.ShowDialog() != DialogResult.OK) return;
                path = dialog.FileName;
            }

            try
            {
                SystemSettings loaded = SystemSettings.LoadFrom(path);
                // 시리얼·종류는 이 장비의 값을 그대로 보여 준다 (다른 장비 설정 파일일 수 있음)
                for (int i = 0; i < loaded.Channels.Count; i++)
                {
                    loaded.Channels[i].Serial = app.System.Channels[i].Serial;
                    loaded.Channels[i].Type = app.System.Channels[i].Type;
                }
                ShowSettings(loaded);
                app.WriteLog("SYSTEM: 설정 파일 읽음 - " + path + " (SAVE 해야 적용됩니다)");
            }
            catch (Exception ex)
            {
                MessageBox.Show("설정 파일을 읽을 수 없습니다:\n" + ex.Message, "LOAD", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// SAVE: 저장할 파일을 고른다. 고른 파일에 저장하고, 실행 중 설정과 실행 파일 옆 system.xml 에도 적용한다.
        /// 채널 설정은 실행 중인 채널 객체에 바로 들어간다 (Timeout·Packet 은 다음 연결부터).
        /// </summary>
        private void btnSave_Click(object sender, EventArgs e)
        {
            object[][] rows;
            string problem = ReadChannelRows(out rows);
            if (problem != null)
            {
                MessageBox.Show(problem, "SAVE", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string path;
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "설정 저장";
                dialog.Filter = SettingsFilter;
                dialog.DefaultExt = "xml";
                dialog.AddExtension = true;
                dialog.OverwritePrompt = true;
                dialog.InitialDirectory = SystemFolder();
                dialog.FileName = "system.xml";
                if (dialog.ShowDialog() != DialogResult.OK) return;
                path = dialog.FileName;
            }

            SystemSettings s = app.System;
            s.BasePath = pathBoxes[0].Text.Trim();
            s.SystemPath = pathBoxes[1].Text.Trim();
            s.RecipePath = pathBoxes[2].Text.Trim();
            s.LogPath = pathBoxes[3].Text.Trim();
            s.ResultPath = pathBoxes[4].Text.Trim();
            s.SaveAsJpg = rdoJpg.Checked;
            s.OriginSave = chkOriginSave.Checked;
            s.OriginNgOnly = chkOriginNgOnly.Checked;
            s.ResultSave = chkResultSave.Checked;
            s.ResultNgOnly = chkResultNgOnly.Checked;
            s.AutoConnect = chkAutoConnect.Checked;
            s.ParallelInspect = chkParallel.Checked;
            s.MaxConsecutiveErrors = (int)numMaxErrors.Value;
            s.ChannelResponseTimeoutMs = (int)numTimeout.Value;

            // [주의] 채널 객체는 CameraChannel 이 같이 쓰므로 바꿔 끼우지 않고 값만 넣는다
            for (int i = 0; i < rows.Length && i < s.Channels.Count; i++)
            {
                ChannelSettings c = s.Channels[i];
                c.Name = (string)rows[i][0];
                c.Enabled = (bool)rows[i][1];
                c.PixelX = (double)rows[i][2];
                c.PixelY = (double)rows[i][3];
                c.TimeoutMs = (int)rows[i][4];
                c.PacketSize = (int)rows[i][5];
            }
            s.EnsureChannels();   // 빈 이름 → CAMn

            try
            {
                app.SaveSystem();   // 실행 중 설정 + 실행 파일 옆 system.xml
                s.SaveTo(path);     // 고른 파일
                ShowSettings(s);
                app.WriteLog("SYSTEM: 설정 저장 - " + path);
                MessageBox.Show("저장되었습니다:\n" + path, "SAVE", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("저장할 수 없습니다:\n" + ex.Message, "SAVE", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SelectFolder(TextBox target)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.SelectedPath = target.Text;
                if (dialog.ShowDialog() == DialogResult.OK) target.Text = dialog.SelectedPath;
            }
        }

        #endregion
    }
}
