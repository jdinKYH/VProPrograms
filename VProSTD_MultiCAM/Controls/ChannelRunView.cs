using Cognex.VisionPro;
using Cognex.VisionPro.Display;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// RUN 탭의 칸 하나 (채널 1개).
    ///   제목줄 : CAMn 이름 / 판정(OK·NG·ERROR·OFF) / 시간 / 카운트 / RUN ONCE / 확대(⤢, 제목줄 더블클릭)
    ///   아래   : 검사 결과 이미지 (CogRecordDisplay)
    /// 결과 표는 RunPage 아래쪽에 채널별로 따로 있다.
    /// </summary>
    public class ChannelRunView : UserControl
    {
        private readonly CameraChannel channel;
        private readonly Label lblTitle;
        private readonly Label lblJudge;
        private readonly Label lblInfo;
        private readonly Button btnRunOnce;
        private readonly Button btnZoom;
        private readonly CogRecordDisplay display;

        public event Action<int> RunOnceRequested;
        public event Action<int> ZoomRequested;

        public ChannelRunView(CameraChannel channel)
        {
            this.channel = channel;
            BackColor = Theme.Panel;

            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 40;
            header.BackColor = Theme.Input;

            lblTitle = Ui.MakeLabel("", 11F, true);
            lblTitle.ForeColor = Theme.Text;
            lblTitle.Bounds = new Rectangle(8, 0, 170, 40);
            lblTitle.AutoEllipsis = true;

            lblJudge = new Label();
            lblJudge.Bounds = new Rectangle(180, 5, 90, 30);
            lblJudge.TextAlign = ContentAlignment.MiddleCenter;
            lblJudge.Font = new Font(Ui.FontName, 13F, FontStyle.Bold);

            lblInfo = Ui.MakeLabel("", 9.5F);
            lblInfo.Bounds = new Rectangle(278, 0, 300, 40);
            lblInfo.Paint += lblInfo_Paint;   // 글자는 직접 그린다 (Text 는 비워 둠)

            btnRunOnce = Ui.MakeButton("RUN ONCE", Theme.Button, 9.5F);
            btnRunOnce.Size = new Size(100, 30);
            btnRunOnce.Click += (s, e) => { if (RunOnceRequested != null) RunOnceRequested(channel.Index); };

            btnZoom = Ui.MakeButton("⤢", Theme.Button, 11F);
            btnZoom.Size = new Size(36, 30);
            btnZoom.Click += (s, e) => RaiseZoom();

            header.Controls.Add(lblTitle);
            header.Controls.Add(lblJudge);
            header.Controls.Add(lblInfo);
            header.Controls.Add(btnRunOnce);
            header.Controls.Add(btnZoom);
            header.Resize += (s, e) =>
            {
                btnZoom.Location = new Point(header.Width - btnZoom.Width - 4, 5);
                btnRunOnce.Location = new Point(btnZoom.Left - btnRunOnce.Width - 6, 5);
                lblInfo.Width = Math.Max(40, btnRunOnce.Left - lblInfo.Left - 4);
            };
            header.DoubleClick += (s, e) => RaiseZoom();
            lblTitle.DoubleClick += (s, e) => RaiseZoom();
            lblInfo.DoubleClick += (s, e) => RaiseZoom();

            Panel panelDisplay = new Panel();
            panelDisplay.Dock = DockStyle.Fill;
            panelDisplay.BackColor = Theme.Display;
            display = new CogRecordDisplay();   // Cognex 컨트롤이라 코드로 넣음
            display.Dock = DockStyle.Fill;
            panelDisplay.Controls.Add(display);

            Controls.Add(panelDisplay);
            Controls.Add(header);

            ShowJudge(null, "");
            RefreshHeader();
        }

        public int Index
        {
            get { return channel.Index; }
        }

        private void RaiseZoom()
        {
            if (ZoomRequested != null) ZoomRequested(channel.Index);
        }

        /// <summary>제목, 카운트, 검사 대상 여부(OFF) 표시</summary>
        public void RefreshHeader()
        {
            lblTitle.Text = channel.Label + (channel.DisplayName != channel.Label ? " " + channel.DisplayName : "");
            if (!channel.IsInspected) ShowJudge(null, "OFF");
            else if (lblJudge.Text == "OFF") ShowJudge(null, "");
            ShowCounts(lastTimeText);
        }

        private string lastTimeText = "";

        // 제목줄 시간·카운트 조각 (OK 는 초록, NG 는 빨강). 조각마다 앞에 띄어쓰기를 둔다 (끝 띄어쓰기는 폭 재기에서 빠질 수 있음)
        private string[] infoTexts = new string[0];
        private Color[] infoColors = new Color[0];

        private void ShowCounts(string timeText)
        {
            lastTimeText = timeText;
            int total = channel.TotalCount;
            double yield = total > 0 ? channel.OkCount * 100.0 / total : 0;
            infoTexts = new string[]
            {
                timeText + "   T " + total.ToString("N0"),
                "  OK " + channel.OkCount.ToString("N0"),
                "  NG " + channel.NgCount.ToString("N0"),
                "  " + yield.ToString("0.0") + "%"
            };
            infoColors = new Color[] { Theme.SubText, Theme.OkText, Theme.NgText, Theme.SubText };
            lblInfo.Invalidate();
        }

        /// <summary>시간·카운트 그리기 (lblInfo.Text 는 비워 두고 조각마다 색을 달리해 그림)</summary>
        private void lblInfo_Paint(object sender, PaintEventArgs e)
        {
            Font font = lblInfo.Font;
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int x = 0;
            int y = (lblInfo.Height - font.Height) / 2;
            for (int i = 0; i < infoTexts.Length; i++)
            {
                if (x >= lblInfo.Width) break;
                TextRenderer.DrawText(e.Graphics, infoTexts[i], font, new Point(x, y), infoColors[i], flags);
                x += TextRenderer.MeasureText(e.Graphics, infoTexts[i], font, new Size(int.MaxValue, int.MaxValue), flags).Width;
            }
        }

        /// <summary>판정 칸: judge = "OK"/"NG"/"ERROR", null 이면 text 를 회색으로 (대기 "-", 검사 안 함 "OFF")</summary>
        private void ShowJudge(string judge, string text)
        {
            Color back;
            Color fore;
            Ui.JudgeColors(judge, out back, out fore);
            lblJudge.Text = judge ?? (text.Length > 0 ? text : "-");
            lblJudge.BackColor = back;
            lblJudge.ForeColor = fore;
        }

        /// <summary>
        /// 검사 결과 표시 (화면 스레드). 결과 이미지 Record 가 없으면 입력 이미지를 보여 준다.
        /// 이미지 표시에 실패하면 예외 (RunPage 가 로그에 남김). 판정·카운트는 먼저 바꾼다.
        /// </summary>
        public void ShowResult(ChannelRunResult run)
        {
            InspectionResult result = run.Result;
            ShowJudge(result.JudgeText, "");
            ShowCounts("#" + run.Seq + "  " + result.TimeMs.ToString("0.0") + " ms");

            if (result.Record != null) display.Record = result.Record;
            else if (result.Image != null) display.Image = result.Image;
            else return;
            display.Fit(true);
        }

        /// <summary>
        /// 검사 그래픽이 그려진 화면을 그림으로 만든다 (결과 이미지 저장용, 화면 스레드). 실패하면 예외.
        /// </summary>
        public Image CreateResultBitmap()
        {
            return display.CreateContentBitmap(CogDisplayContentBitmapConstants.Image, null, 0);
        }

        /// <summary>레시피가 바뀌면 화면을 비운다</summary>
        public void Clear()
        {
            try
            {
                display.Record = null;
                display.Image = null;
            }
            catch
            {
            }
            lastTimeText = "";
            ShowJudge(null, "");
            RefreshHeader();
        }

        public void SetRunOnceEnabled(bool enabled)
        {
            btnRunOnce.Enabled = enabled && channel.IsInspected;
        }
    }
}
