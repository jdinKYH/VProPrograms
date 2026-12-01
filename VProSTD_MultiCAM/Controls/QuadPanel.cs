using System;
using System.Drawing;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 4분할 화면: 칸 4개를 2x2 로 놓는다 (CAM1 왼쪽 위, CAM2 오른쪽 위, CAM3 왼쪽 아래, CAM4 오른쪽 아래).
    /// Zoom(n) 이면 n 번 칸만 전체 크기로 보이고, 나머지 칸은 숨긴다. Zoom(0) 이면 다시 4분할.
    /// (0단계 시험 F: 숨긴 Display 로도 결과 이미지가 똑같이 만들어지므로 숨겨도 된다)
    /// </summary>
    public class QuadPanel : Panel
    {
        private readonly Control[] _cells = new Control[4];
        private const int Gap = 6;

        /// <summary>확대한 칸 번호 (1~4), 4분할이면 0</summary>
        public int ZoomedIndex { get; private set; }

        /// <summary>확대 상태가 바뀜 (확대한 칸 번호, 0 = 4분할)</summary>
        public event Action<int> ZoomChanged;

        public QuadPanel()
        {
            BackColor = Theme.Background;
            DoubleBuffered = true;
        }

        /// <summary>칸 넣기 (index 1~4)</summary>
        public void SetCell(int index, Control cell)
        {
            _cells[index - 1] = cell;
            Controls.Add(cell);
            PerformLayout();
        }

        /// <summary>n 번 칸 확대 (0 = 4분할). 같은 칸을 다시 확대하면 4분할로 돌아간다.</summary>
        public void ToggleZoom(int index)
        {
            Zoom(ZoomedIndex == index ? 0 : index);
        }

        public void Zoom(int index)
        {
            if (index < 0 || index > 4) index = 0;
            if (ZoomedIndex == index) return;
            ZoomedIndex = index;
            PerformLayout();
            if (ZoomChanged != null) ZoomChanged(index);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);

            Rectangle area = ClientRectangle;
            int halfWidth = (area.Width - Gap) / 2;
            int halfHeight = (area.Height - Gap) / 2;

            for (int i = 0; i < 4; i++)
            {
                Control cell = _cells[i];
                if (cell == null) continue;

                if (ZoomedIndex == 0)
                {
                    int column = i % 2;
                    int row = i / 2;
                    cell.Bounds = new Rectangle(area.X + column * (halfWidth + Gap), area.Y + row * (halfHeight + Gap), halfWidth, halfHeight);
                    cell.Visible = true;
                }
                else if (ZoomedIndex == i + 1)
                {
                    cell.Bounds = area;
                    cell.Visible = true;
                    cell.BringToFront();
                }
                else
                {
                    cell.Visible = false;
                }
            }
        }
    }
}
