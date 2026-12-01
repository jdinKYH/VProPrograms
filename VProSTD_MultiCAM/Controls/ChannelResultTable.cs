using System;
using System.Drawing;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 채널 하나의 결과 표 (RUN 탭 아래쪽). 표 2개를 들고 있고 하나만 보인다.
    ///   최근 값 (4분할일 때) : 한 줄 = 항목 하나. 항목 / 종류(In·Out) / 값. Out 값이 True/False 면 초록/빨강
    ///   이력    (확대했을 때): 한 줄 = 검사 1회. Time / Seq / Judge / 항목들 (최신이 맨 위, VProSTD 결과 표와 같음)
    /// 이력은 보이지 않을 때도 계속 쌓으므로 확대하는 순간 바로 보인다.
    /// CogResultsAnalysisTool 에는 항목별 판정이 없다. 기준을 넘었는지 보려면 Job 에 Output 식(예: WIDTH_OK)을 만든다.
    /// </summary>
    public class ChannelResultTable : Panel
    {
        private const int MaxHistoryRows = 500;

        private readonly int _index;
        private readonly Label lblTitle;
        private readonly DataGridView gridLatest;
        private readonly DataGridView gridHistory;

        public ChannelResultTable(int index)
        {
            _index = index;
            BackColor = Theme.Background;

            lblTitle = Ui.MakeLabel("CAM" + index, 9.5F, true);
            lblTitle.Dock = DockStyle.Top;
            lblTitle.Height = 24;
            lblTitle.ForeColor = Theme.Text;

            gridLatest = Ui.MakeGrid();
            gridLatest.Dock = DockStyle.Fill;
            gridLatest.Columns.Add("Item", "항목");
            gridLatest.Columns.Add("Kind", "종류");
            gridLatest.Columns.Add("Value", "값");
            gridLatest.Columns[0].FillWeight = 45;
            gridLatest.Columns[1].FillWeight = 18;
            gridLatest.Columns[2].FillWeight = 37;

            gridHistory = Ui.MakeGrid();
            gridHistory.Dock = DockStyle.Fill;
            gridHistory.Visible = false;

            Controls.Add(gridLatest);
            Controls.Add(gridHistory);
            Controls.Add(lblTitle);
        }

        /// <summary>true = 이력 표, false = 최근 값 표</summary>
        public void ShowHistory(bool history)
        {
            gridHistory.Visible = history;
            gridLatest.Visible = !history;
        }

        public void Clear()
        {
            gridLatest.Rows.Clear();
            gridHistory.Rows.Clear();
            gridHistory.Columns.Clear();
            lblTitle.Text = "CAM" + _index;
        }

        public void Add(ChannelRunResult run)
        {
            InspectionResult result = run.Result;
            lblTitle.Text = "CAM" + _index + "   #" + run.Seq + "  " + run.Mode + "  " + result.JudgeText + "  " + DateTime.Now.ToString("HH:mm:ss.fff");
            FillLatest(result);
            AddHistoryRow(run);
        }

        private void FillLatest(InspectionResult result)
        {
            // 오류 결과(항목 없음)는 이전 항목 이름을 두고 값만 비운다 (표가 지워지지 않게)
            if (result.OutputNames.Count == 0)
            {
                foreach (DataGridViewRow row in gridLatest.Rows)
                {
                    row.Cells[2].Value = "";
                    row.Cells[2].Style.ForeColor = Theme.Text;
                }
                return;
            }

            gridLatest.Rows.Clear();
            for (int i = 0; i < result.OutputNames.Count; i++)
            {
                string kind = i < result.OutputKinds.Count ? result.OutputKinds[i] : "";
                string value = i < result.OutputValues.Count ? result.OutputValues[i] : "";
                int rowIndex = gridLatest.Rows.Add(result.OutputNames[i], kind, value);

                Color color = Theme.Text;
                if (kind == "Out" && string.Equals(value, "True", StringComparison.OrdinalIgnoreCase)) color = Theme.OkText;
                else if (kind == "Out" && string.Equals(value, "False", StringComparison.OrdinalIgnoreCase)) color = Theme.NgText;
                else if (value == "ERR") color = Theme.Amber;
                gridLatest.Rows[rowIndex].Cells[2].Style.ForeColor = color;
            }
            gridLatest.ClearSelection();
        }

        private void AddHistoryRow(ChannelRunResult run)
        {
            InspectionResult result = run.Result;
            bool noOutputs = result.OutputNames.Count == 0 && gridHistory.Columns.Count > 0;

            if (!noOutputs && !SameColumns(result))
            {
                gridHistory.Rows.Clear();
                gridHistory.Columns.Clear();
                gridHistory.Columns.Add("Time", "Time");
                gridHistory.Columns.Add("Seq", "Seq");
                gridHistory.Columns.Add("Judge", "Judge");
                foreach (string name in result.OutputNames) gridHistory.Columns.Add(name, name);
            }

            object[] cells = new object[gridHistory.Columns.Count];
            cells[0] = DateTime.Now.ToString("HH:mm:ss.fff");
            cells[1] = run.Seq;
            cells[2] = result.JudgeText;
            for (int i = 0; i < result.OutputValues.Count && 3 + i < cells.Length; i++) cells[3 + i] = result.OutputValues[i];

            gridHistory.Rows.Insert(0, cells);
            gridHistory.Rows[0].Cells[2].Style.ForeColor = result.Ok ? Theme.OkText : Theme.NgText;

            while (gridHistory.Rows.Count > MaxHistoryRows) gridHistory.Rows.RemoveAt(gridHistory.Rows.Count - 1);
            gridHistory.ClearSelection();
        }

        private bool SameColumns(InspectionResult result)
        {
            if (gridHistory.Columns.Count != 3 + result.OutputNames.Count) return false;
            for (int i = 0; i < result.OutputNames.Count; i++)
            {
                if (gridHistory.Columns[3 + i].Name != result.OutputNames[i]) return false;
            }
            return true;
        }
    }
}
