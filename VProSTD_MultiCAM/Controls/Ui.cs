using System.Drawing;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 코드로 만드는 화면(4분할 페이지)에서 쓰는 컨트롤 모양. VProSTD 디자이너 화면과 같은 색·글꼴을 쓴다 (Theme).
    /// </summary>
    public static class Ui
    {
        public const string FontName = "맑은 고딕";

        public static Button MakeButton(string text, Color backColor, float fontSize = 11F)
        {
            Button button = new Button();
            button.Text = text;
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = backColor;
            button.ForeColor = Theme.Text;
            button.FlatAppearance.BorderColor = backColor == Theme.Button ? Theme.Border : backColor;
            button.FlatAppearance.MouseOverBackColor = backColor == Theme.Button ? Theme.ButtonHover : ControlPaint.Light(backColor, 0.2f);
            button.FlatAppearance.MouseDownBackColor = backColor == Theme.Button ? Theme.ButtonDown : ControlPaint.Dark(backColor, 0.1f);
            button.Font = new Font(FontName, fontSize, FontStyle.Bold);
            button.UseVisualStyleBackColor = false;
            button.Cursor = Cursors.Hand;
            return button;
        }

        public static Button MakeButton(string text)
        {
            return MakeButton(text, Theme.Button);
        }

        public static Label MakeLabel(string text, float fontSize = 10F, bool bold = false)
        {
            Label label = new Label();
            label.Text = text;
            label.ForeColor = Theme.SubText;
            label.BackColor = Color.Transparent;
            label.Font = new Font(FontName, fontSize, bold ? FontStyle.Bold : FontStyle.Regular);
            label.AutoSize = false;
            label.TextAlign = ContentAlignment.MiddleLeft;
            return label;
        }

        public static TextBox MakeTextBox()
        {
            TextBox box = new TextBox();
            box.BackColor = Theme.Input;
            box.ForeColor = Theme.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Font = new Font(FontName, 10F);
            return box;
        }

        public static CheckBox MakeCheckBox(string text)
        {
            CheckBox box = new CheckBox();
            box.Text = text;
            box.ForeColor = Theme.Text;
            box.BackColor = Color.Transparent;
            box.Font = new Font(FontName, 10F);
            return box;
        }

        /// <summary>
        /// 결과 표 모양 (VProSTD RUN 탭 결과 표와 같음)
        /// </summary>
        public static DataGridView MakeGrid()
        {
            DataGridView grid = new DataGridView();
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.BackgroundColor = Theme.Input;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeight = 28;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.EnableHeadersVisualStyles = false;
            grid.GridColor = Theme.Border;
            grid.MultiSelect = false;
            grid.ReadOnly = true;
            grid.RowHeadersVisible = false;
            grid.RowTemplate.Height = 24;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;

            grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Panel;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.SubText;
            grid.ColumnHeadersDefaultCellStyle.Font = new Font(FontName, 9F, FontStyle.Bold);
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Panel;

            grid.DefaultCellStyle.BackColor = Theme.Input;
            grid.DefaultCellStyle.ForeColor = Theme.Text;
            grid.DefaultCellStyle.Font = new Font("Consolas", 10F);
            grid.DefaultCellStyle.SelectionBackColor = Theme.ButtonHover;
            grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Theme.Panel;
            return grid;
        }

        /// <summary>
        /// 테두리가 있는 어두운 패널 (칸, 오른쪽 버튼 영역)
        /// </summary>
        public static Panel MakePanel()
        {
            Panel panel = new Panel();
            panel.BackColor = Theme.Panel;
            panel.Paint += (s, e) =>
            {
                Control c = (Control)s;
                using (Pen pen = new Pen(Theme.Border))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1);
                }
            };
            return panel;
        }

        /// <summary>
        /// 판정 글자 → (바탕색, 글자색)
        /// </summary>
        public static void JudgeColors(string judge, out Color back, out Color fore)
        {
            fore = Color.White;
            if (judge == "OK") back = Theme.OkFill;
            else if (judge == "NG") back = Theme.NgFill;
            else if (judge == "ERROR") back = Color.FromArgb(200, 110, 0);
            else
            {
                back = Theme.Button;
                fore = Theme.SubText;
            }
        }

        /// <summary>
        /// 다른 스레드에서 온 일을 화면 스레드에서 실행한다 (기다리지 않음). 화면이 닫혔으면 무시.
        /// </summary>
        public static void Post(Control control, MethodInvoker action)
        {
            if (control.IsDisposed || !control.IsHandleCreated) return;
            if (!control.InvokeRequired)
            {
                action();
                return;
            }
            try
            {
                control.BeginInvoke(action);
            }
            catch (System.InvalidOperationException)
            {
                // 화면이 닫히는 중
            }
        }
    }
}
