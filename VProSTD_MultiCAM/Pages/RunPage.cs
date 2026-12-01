using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// [RUN] 탭: 검사 실행 화면 (칸 4개라 디자이너 없이 코드로 만든다)
    ///   왼쪽 위  : 채널 4분할 (판정·시간·카운트·RUN ONCE, 결과 이미지). 칸 제목줄 더블클릭 / ⤢ = 확대
    ///   왼쪽 아래: 채널별 결과 표 4개 (최근 값). 확대하면 그 채널의 이력 표만 크게
    ///   오른쪽   : AUTO RUN / STOP / COUNT RESET / MODEL LOAD, 채널별 카운트, Log (하나)
    /// AUTO RUN 은 4채널이 한 회차씩 같이 (RunCoordinator), RUN ONCE 는 칸마다 따로.
    /// </summary>
    public class RunPage : UserControl
    {
        private const int MaxLogLines = 2000;

        private MultiVisionApp app;
        private RunCoordinator run;

        private readonly QuadPanel quad = new QuadPanel();
        private readonly ChannelRunView[] views = new ChannelRunView[4];
        private readonly ChannelResultTable[] tables = new ChannelResultTable[4];
        private readonly TableLayoutPanel tableArea = new TableLayoutPanel();

        private Button btnAutoRun;
        private Button btnStop;
        private Button btnCountReset;
        private Button btnModelLoad;
        private Label lblSummary;

        /// <summary>카운트 요약 한 줄의 한 조각 (OK 는 초록, NG 는 빨강으로 그리기 위해 나눔)</summary>
        private class SummaryPart
        {
            public string Text;
            public Color Color;

            public SummaryPart(string text, Color color)
            {
                Text = text;
                Color = color;
            }
        }

        private readonly List<List<SummaryPart>> summaryRows = new List<List<SummaryPart>>();
        private ListBox listLog;

        private bool stopping;   // STOP 을 눌렀고 회차가 끝나기를 기다리는 중
        private int onceRunning; // 진행 중인 RUN ONCE 수

        /// <summary>Log 목록에 넣는 한 줄 (글자 + 종류)</summary>
        private class LogLine
        {
            public string Text;
            public LogKind Kind;

            public override string ToString()
            {
                return Text;
            }
        }

        public RunPage()
        {
            BackColor = Theme.Background;
            Padding = new Padding(10);
        }

        public void Init(MultiVisionApp visionApp, RunCoordinator coordinator)
        {
            app = visionApp;
            run = coordinator;

            BuildRightPanel();

            // 왼쪽: 위 4분할 + 아래 결과 표
            Panel left = new Panel();
            left.Dock = DockStyle.Fill;
            left.BackColor = Theme.Background;

            tableArea.Dock = DockStyle.Bottom;
            tableArea.Height = 240;
            tableArea.ColumnCount = 4;
            tableArea.RowCount = 1;
            tableArea.BackColor = Theme.Background;
            tableArea.Padding = new Padding(0, 6, 0, 0);
            for (int i = 0; i < 4; i++) tableArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
            tableArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            quad.Dock = DockStyle.Fill;
            quad.ZoomChanged += OnZoomChanged;

            for (int i = 0; i < 4; i++)
            {
                views[i] = new ChannelRunView(app.Channels[i]);
                views[i].RunOnceRequested += index => RunOnce(index);
                views[i].ZoomRequested += index => quad.ToggleZoom(index);
                quad.SetCell(i + 1, views[i]);

                tables[i] = new ChannelResultTable(i + 1);
                tables[i].Dock = DockStyle.Fill;
                tables[i].Margin = new Padding(i == 0 ? 0 : 3, 0, i == 3 ? 0 : 3, 0);
                tableArea.Controls.Add(tables[i], i, 0);
            }

            left.Controls.Add(quad);
            left.Controls.Add(tableArea);

            Panel gap = new Panel();
            gap.Dock = DockStyle.Right;
            gap.Width = 10;
            gap.BackColor = Theme.Background;

            Controls.Add(left);
            Controls.Add(gap);
            Controls.Add(rightPanel);

            app.LogAdded += (text, kind) => Ui.Post(this, () => AddLog(text, kind));
            app.RecipeChanged += OnRecipeChanged;
            app.SystemChanged += RefreshViews;
            app.RecipeSettingsChanged += RefreshViews;

            RefreshViews();
            UpdateButtons();
        }

        private Panel rightPanel;

        private void BuildRightPanel()
        {
            rightPanel = Ui.MakePanel();
            rightPanel.Dock = DockStyle.Right;
            rightPanel.Width = 420;

            btnAutoRun = Ui.MakeButton("AUTO RUN", Theme.Blue, 14F);
            btnAutoRun.Bounds = new Rectangle(10, 10, 196, 56);
            btnStop = Ui.MakeButton("STOP", Theme.Red, 14F);
            btnStop.Bounds = new Rectangle(214, 10, 196, 56);
            btnCountReset = Ui.MakeButton("COUNT RESET", Theme.Button, 11F);
            btnCountReset.Bounds = new Rectangle(10, 74, 196, 44);
            btnModelLoad = Ui.MakeButton("MODEL LOAD", Theme.Button, 11F);
            btnModelLoad.Bounds = new Rectangle(214, 74, 196, 44);

            lblSummary = new Label();
            lblSummary.Bounds = new Rectangle(10, 128, 400, 112);
            lblSummary.BackColor = Theme.Input;
            lblSummary.ForeColor = Theme.Text;
            lblSummary.Font = new Font("Consolas", 10.5F);
            lblSummary.Padding = new Padding(6);
            lblSummary.Paint += lblSummary_Paint;   // 글자는 직접 그린다 (Text 는 비워 둠)

            Label lblLog = Ui.MakeLabel("LOG", 10F, true);
            lblLog.Bounds = new Rectangle(10, 248, 200, 24);

            listLog = new ListBox();
            listLog.Bounds = new Rectangle(10, 274, 400, 560);
            listLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            listLog.BackColor = Theme.Input;
            listLog.ForeColor = Theme.Text;
            listLog.BorderStyle = BorderStyle.FixedSingle;
            listLog.DrawMode = DrawMode.OwnerDrawFixed;
            listLog.Font = new Font("Consolas", 9.5F);
            listLog.ItemHeight = 19;
            listLog.HorizontalScrollbar = true;
            listLog.IntegralHeight = false;
            listLog.DrawItem += listLog_DrawItem;

            Button btnLogClear = Ui.MakeButton("LOG CLEAR", Theme.Button, 9.5F);
            btnLogClear.Size = new Size(120, 32);
            btnLogClear.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

            rightPanel.Controls.Add(btnAutoRun);
            rightPanel.Controls.Add(btnStop);
            rightPanel.Controls.Add(btnCountReset);
            rightPanel.Controls.Add(btnModelLoad);
            rightPanel.Controls.Add(lblSummary);
            rightPanel.Controls.Add(lblLog);
            rightPanel.Controls.Add(listLog);
            rightPanel.Controls.Add(btnLogClear);
            rightPanel.Resize += (s, e) =>
            {
                btnLogClear.Location = new Point(rightPanel.Width - btnLogClear.Width - 10, rightPanel.Height - btnLogClear.Height - 10);
                listLog.Height = Math.Max(60, btnLogClear.Top - 8 - listLog.Top);
            };

            btnAutoRun.Click += btnAutoRun_Click;
            btnStop.Click += btnStop_Click;
            btnCountReset.Click += btnCountReset_Click;
            btnModelLoad.Click += btnModelLoad_Click;
            btnLogClear.Click += (s, e) => listLog.Items.Clear();
        }

        #region 화면 상태

        private void OnRecipeChanged()
        {
            foreach (ChannelRunView view in views) view.Clear();
            foreach (ChannelResultTable table in tables) table.Clear();
            RefreshViews();
        }

        private void RefreshViews()
        {
            foreach (ChannelRunView view in views) view.RefreshHeader();
            ShowSummary();
            UpdateButtons();
        }

        private void OnZoomChanged(int index)
        {
            // 확대: 그 채널 이력 표만 전체 너비로. 4분할: 최근 값 표 4개
            for (int i = 0; i < 4; i++)
            {
                bool show = index == 0 || index == i + 1;
                tables[i].Visible = show;
                tables[i].ShowHistory(index != 0);
                tableArea.ColumnStyles[i].Width = index == 0 ? 25F : (show ? 100F : 0F);
            }
        }

        /// <summary>오른쪽 채널별 카운트 요약</summary>
        private void ShowSummary()
        {
            summaryRows.Clear();
            foreach (CameraChannel channel in app.Channels)
            {
                int total = channel.TotalCount;
                double yield = total > 0 ? channel.OkCount * 100.0 / total : 0;
                string name = channel.Label + (channel.IsInspected ? "" : " OFF");

                List<SummaryPart> row = new List<SummaryPart>();
                row.Add(new SummaryPart(name.PadRight(9) + "T " + total.ToString("N0").PadLeft(6) + "  ", Theme.Text));
                row.Add(new SummaryPart("OK " + channel.OkCount.ToString("N0").PadLeft(6), Theme.OkText));
                row.Add(new SummaryPart("  ", Theme.Text));
                row.Add(new SummaryPart("NG " + channel.NgCount.ToString("N0").PadLeft(5), Theme.NgText));
                row.Add(new SummaryPart("  " + yield.ToString("0.0").PadLeft(5) + "%", Theme.Text));
                summaryRows.Add(row);
            }
            lblSummary.Invalidate();
        }

        /// <summary>
        /// 카운트 요약 그리기. 글꼴이 고정폭(Consolas)이라 글자 수 × 글자 폭으로 다음 조각 위치를 정한다.
        /// </summary>
        private void lblSummary_Paint(object sender, PaintEventArgs e)
        {
            Font font = lblSummary.Font;
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            float charWidth = TextRenderer.MeasureText(e.Graphics, "0000000000", font, new Size(int.MaxValue, int.MaxValue), flags).Width / 10F;

            int y = lblSummary.Padding.Top;
            foreach (List<SummaryPart> row in summaryRows)
            {
                int column = 0;
                foreach (SummaryPart part in row)
                {
                    int x = lblSummary.Padding.Left + (int)Math.Round(column * charWidth);
                    TextRenderer.DrawText(e.Graphics, part.Text, font, new Point(x, y), part.Color, flags);
                    column += part.Text.Length;
                }
                y += font.Height;
            }
        }

        private void UpdateButtons()
        {
            bool auto = app.IsAutoRunning;
            bool hung = run.IsHung;
            btnAutoRun.Enabled = !auto && !hung && onceRunning == 0;
            btnStop.Enabled = auto && !stopping;
            btnStop.Text = stopping ? "정지 중..." : "STOP";
            btnModelLoad.Enabled = !auto && onceRunning == 0;
            btnCountReset.Enabled = !auto;
            foreach (ChannelRunView view in views) view.SetRunOnceEnabled(!auto && !hung);
        }

        #endregion

        #region 결과 표시

        /// <summary>
        /// 채널 결과를 화면에 보여 주고, 저장할 결과 화면 그림을 만든다 (화면 스레드). 저장할 것이 없으면 null.
        /// </summary>
        private Image ShowResult(ChannelRunResult result)
        {
            ChannelRunView view = views[result.Index - 1];
            tables[result.Index - 1].Add(result);
            try
            {
                view.ShowResult(result);
            }
            catch (Exception ex)
            {
                app.WriteLog(result.Index, "화면 표시 실패: " + ex.Message, LogKind.Warning);
                return null;
            }

            if (result.Result.Image == null || !app.System.ShouldSaveResult(result.Result.Ok)) return null;
            try
            {
                return view.CreateResultBitmap();
            }
            catch (Exception ex)
            {
                app.WriteLog(result.Index, "결과 화면 그림 만들기 실패: " + ex.Message, LogKind.Warning);
                return null;
            }
        }

        /// <summary>
        /// 결과 표시 → 이미지 저장 (저장은 작업 스레드, 끝날 때까지 기다린 뒤 그림 정리)
        /// </summary>
        private async Task ShowAndSaveAsync(IList<ChannelRunResult> results)
        {
            List<Task> saves = new List<Task>();
            List<Image> bitmaps = new List<Image>();
            foreach (ChannelRunResult result in results)
            {
                Image bitmap = ShowResult(result);
                if (bitmap != null) bitmaps.Add(bitmap);
                saves.Add(run.SaveImagesAsync(result, bitmap));
            }
            ShowSummary();

            try
            {
                await Task.WhenAll(saves);
            }
            finally
            {
                foreach (Image bitmap in bitmaps) bitmap.Dispose();
            }
        }

        #endregion

        #region AUTO RUN / STOP / RUN ONCE

        private async void btnAutoRun_Click(object sender, EventArgs e)
        {
            // File Mode 에서 끝까지 읽은 폴더는 처음부터 (VProSTD 와 달리 4채널은 끝에서 처음으로 돌아가며 계속 검사)
            foreach (CameraChannel channel in app.Channels)
            {
                if (app.FileMode && !channel.Files.HasNext) channel.Files.Rewind();
            }

            stopping = false;
            Task<string> auto = run.RunAutoAsync(cycle => ShowAndSaveAsync(cycle.Channels));
            UpdateButtons();   // RunAutoAsync 가 IsAutoRunning 을 켠 뒤

            string reason = await auto;
            stopping = false;
            UpdateButtons();
            ShowSummary();

            if (reason != "STOP")
            {
                MessageBox.Show("AUTO RUN 을 시작하지 못했거나 멈췄습니다.\n\n" + reason, "AUTO RUN", MessageBoxButtons.OK,
                    run.IsHung ? MessageBoxIcon.Error : MessageBoxIcon.Warning);
            }
        }

        private void btnStop_Click(object sender, EventArgs e)
        {
            if (!app.IsAutoRunning) return;
            stopping = true;
            run.StopAuto();   // 진행 중인 회차가 끝나면 멈춤
            UpdateButtons();
        }

        private async void RunOnce(int index)
        {
            if (app.IsAutoRunning) return;
            if (app.RecipeName == null)
            {
                app.WriteLog(index, "RUN ONCE: 레시피를 먼저 불러오세요. (MODEL LOAD)", LogKind.Warning);
                return;
            }

            onceRunning++;
            views[index - 1].SetRunOnceEnabled(false);
            UpdateButtons();
            try
            {
                ChannelRunResult result = await run.RunOnceAsync(index);
                if (result != null) await ShowAndSaveAsync(new[] { result });
                else if (run.IsHung)
                {
                    MessageBox.Show("CAM" + index + " 응답 없음. 프로그램을 다시 시작하세요.", "RUN ONCE", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                onceRunning--;
                UpdateButtons();
            }
        }

        /// <summary>MainForm 이 종료할 때 부른다</summary>
        public void StopIfRunning()
        {
            if (app.IsAutoRunning) run.StopAuto();
        }

        /// <summary>RUN ONCE 가 진행 중인지 (종료·탭 이동 막기)</summary>
        public bool IsBusy
        {
            get { return onceRunning > 0 || app.IsAutoRunning; }
        }

        #endregion

        #region COUNT RESET / MODEL LOAD

        private void btnCountReset_Click(object sender, EventArgs e)
        {
            DialogResult answer = MessageBox.Show("4채널 카운트를 모두 0 으로 초기화할까요?", "COUNT RESET",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            foreach (CameraChannel channel in app.Channels) channel.ResetCounts();
            RefreshViews();
            app.WriteLog("COUNT RESET (4채널)");
        }

        private void btnModelLoad_Click(object sender, EventArgs e)
        {
            string name = RecipeSelectForm.Select(app.System.RecipePath, app.RecipeName);
            if (name == null) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                app.LoadRecipe(name);
            }
            catch (Exception ex)
            {
                app.WriteLog("레시피 불러오기 실패: " + ex.Message, LogKind.Ng);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        #endregion

        #region Log

        /// <summary>Log 에 한 줄 추가 (화면 스레드)</summary>
        private void AddLog(string text, LogKind kind)
        {
            LogLine line = new LogLine();
            line.Text = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + text;
            line.Kind = kind;

            listLog.Items.Add(line);
            while (listLog.Items.Count > MaxLogLines) listLog.Items.RemoveAt(0);
            listLog.TopIndex = listLog.Items.Count - 1;
        }

        private void listLog_DrawItem(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index < 0) return;

            LogLine line = listLog.Items[e.Index] as LogLine;
            if (line == null) return;

            Color color = Theme.Text;
            if (line.Kind == LogKind.Ok) color = Theme.OkText;
            else if (line.Kind == LogKind.Ng) color = Theme.NgText;
            else if (line.Kind == LogKind.Warning) color = Theme.Amber;

            TextRenderer.DrawText(e.Graphics, line.Text, e.Font, e.Bounds, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        #endregion
    }
}
