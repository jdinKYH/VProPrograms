using Cognex.VisionPro.ToolBlock;
using Microsoft.VisualBasic;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// [RECIPE] 탭: 레시피(폴더) 관리 + 채널 Job 편집 (디자이너 없이 코드로 만든다)
    ///   왼쪽 위 : CAM1~CAM4 선택, 그 채널의 레시피 설정 (사용 / 판정 툴 / 화면 Record)
    ///   왼쪽    : 고른 채널의 ToolBlock 편집 화면 (CogToolBlockEditV2) - 편집 화면은 하나만 (4개는 무거움)
    ///   오른쪽  : 레시피 목록, LOAD / NEW / COPY / SAVE / SAVE AS / DELETE / IMPORT
    /// 레시피 = Recipe Path 안의 폴더 (CAM1~4.vpp + recipe.xml). 채널 설정은 SAVE 때 recipe.xml 에 저장된다.
    /// </summary>
    public class RecipePage : UserControl
    {
        private MultiVisionApp app;
        private CogToolBlockEditV2 editor;
        private int selected = 1;      // 편집 중인 채널
        private bool updating;

        private readonly Button[] channelButtons = new Button[4];
        private CheckBox chkUse;
        private TextBox txtAnalysisTool;
        private TextBox txtDisplayRecord;
        private Label lblJobState;
        private ListBox listRecipe;

        public RecipePage()
        {
            BackColor = Theme.Background;
            Padding = new Padding(10);
        }

        public void Init(MultiVisionApp visionApp)
        {
            app = visionApp;

            Panel right = BuildRightPanel();
            Panel top = BuildChannelBar();

            Panel panelEditor = new Panel();
            panelEditor.Dock = DockStyle.Fill;
            panelEditor.BackColor = Theme.Display;
            editor = new CogToolBlockEditV2();   // Cognex 컨트롤이라 코드로 넣음
            editor.Dock = DockStyle.Fill;
            panelEditor.Controls.Add(editor);
            HideFileButtons(editor);

            Panel left = new Panel();
            left.Dock = DockStyle.Fill;
            left.Controls.Add(panelEditor);
            left.Controls.Add(top);

            Panel gap = new Panel();
            gap.Dock = DockStyle.Right;
            gap.Width = 10;
            gap.BackColor = Theme.Background;

            Controls.Add(left);
            Controls.Add(gap);
            Controls.Add(right);

            app.RecipeChanged += OnRecipeChanged;
            app.RecipeUnloading += OnRecipeUnloading;
            app.SystemChanged += RefreshList;   // SYSTEM 탭에서 Recipe Path 를 바꾸면 목록을 다시 읽음

            // [안전] 편집 화면은 이 탭이 보일 때만 ToolBlock 에 연결한다.
            //   연결된 채로 RUN 이 작업 스레드에서 그 ToolBlock 을 실행하면 편집 화면이 화면 스레드로 갱신을 넘기고 기다려서,
            //   화면 스레드가 바쁘거나 그 채널 잠금을 기다리면 서로 멈춘다 (5단계 시험에서 발견).
            //   검사 중(AUTO / RUN ONCE)에는 이 탭으로 올 수 없으므로 편집 화면과 검사가 같은 ToolBlock 을 동시에 쓰지 않는다.
            VisibleChanged += (s, e) =>
            {
                if (Visible) ShowChannel();
                else editor.Subject = null;
            };

            SelectChannel(1);
            RefreshList();
        }

        #region 화면 만들기

        private Panel BuildChannelBar()
        {
            Panel bar = Ui.MakePanel();
            bar.Dock = DockStyle.Top;
            bar.Height = 92;

            int x = 10;
            for (int i = 0; i < 4; i++)
            {
                int index = i + 1;
                Button button = Ui.MakeButton("CAM" + index, Theme.Button, 12F);
                button.Bounds = new Rectangle(x, 10, 110, 40);
                button.Click += (s, e) => SelectChannel(index);
                bar.Controls.Add(button);
                channelButtons[i] = button;
                x += 116;
            }

            lblJobState = Ui.MakeLabel("", 10F);
            lblJobState.Bounds = new Rectangle(x + 10, 10, 700, 40);
            lblJobState.ForeColor = Theme.Text;
            bar.Controls.Add(lblJobState);

            chkUse = Ui.MakeCheckBox("이 채널 사용 (검사)");
            chkUse.Bounds = new Rectangle(12, 56, 180, 28);
            bar.Controls.Add(chkUse);

            Label lblTool = Ui.MakeLabel("판정 툴 이름 (비우면 처음 찾은 것)", 9F);
            lblTool.Bounds = new Rectangle(200, 56, 210, 28);
            txtAnalysisTool = Ui.MakeTextBox();
            txtAnalysisTool.Bounds = new Rectangle(410, 58, 220, 26);

            Label lblRecord = Ui.MakeLabel("화면 Record (비우면 기본)", 9F);
            lblRecord.Bounds = new Rectangle(645, 56, 160, 28);
            txtDisplayRecord = Ui.MakeTextBox();
            txtDisplayRecord.Bounds = new Rectangle(805, 58, 330, 26);

            bar.Controls.Add(lblTool);
            bar.Controls.Add(txtAnalysisTool);
            bar.Controls.Add(lblRecord);
            bar.Controls.Add(txtDisplayRecord);

            chkUse.CheckedChanged += (s, e) => ApplyChannelSettings();
            txtAnalysisTool.TextChanged += (s, e) => ApplyChannelSettings();
            txtDisplayRecord.TextChanged += (s, e) => ApplyChannelSettings();
            return bar;
        }

        private Panel BuildRightPanel()
        {
            Panel right = Ui.MakePanel();
            right.Dock = DockStyle.Right;
            right.Width = 340;

            Label title = Ui.MakeLabel("RECIPE (Recipe Path 의 폴더)", 10F, true);
            title.Bounds = new Rectangle(12, 10, 316, 26);
            right.Controls.Add(title);

            listRecipe = new ListBox();
            listRecipe.Bounds = new Rectangle(12, 40, 316, 400);
            listRecipe.BackColor = Theme.Input;
            listRecipe.ForeColor = Theme.Text;
            listRecipe.BorderStyle = BorderStyle.FixedSingle;
            listRecipe.Font = new Font("Consolas", 12F);
            listRecipe.IntegralHeight = false;
            listRecipe.DoubleClick += (s, e) => LoadSelected();
            right.Controls.Add(listRecipe);

            int y = 452;
            AddButton(right, "LOAD", 12, ref y, false).Click += (s, e) => LoadSelected();
            AddButton(right, "NEW", 172, ref y, true).Click += btnNew_Click;
            AddButton(right, "COPY", 12, ref y, false).Click += btnCopy_Click;
            AddButton(right, "DELETE", 172, ref y, true).Click += btnDelete_Click;
            AddButton(right, "SAVE", 12, ref y, false).Click += btnSave_Click;
            AddButton(right, "SAVE AS", 172, ref y, true).Click += btnSaveAs_Click;
            y += 8;
            Button btnImport = Ui.MakeButton("IMPORT (VProSTD .vpp → 채널)", Theme.Button, 10F);
            btnImport.Bounds = new Rectangle(12, y, 316, 44);
            btnImport.Click += btnImport_Click;
            right.Controls.Add(btnImport);
            y += 56;

            Label help = Ui.MakeLabel("· SAVE: 불러온 레시피의 CAM1~4.vpp 와 recipe.xml\n  (채널 설정·노출·이미지 경로) 저장, 이전 파일 .bak\n" +
                                      "· IMPORT: VProSTD 레시피 .vpp 를 왼쪽에서 고른\n  채널로 가져옴 (노출·판정 툴 이름도)", 9F);
            help.Bounds = new Rectangle(12, y, 316, 90);
            help.TextAlign = ContentAlignment.TopLeft;
            right.Controls.Add(help);
            return right;
        }

        private static Button AddButton(Panel parent, string text, int x, ref int y, bool endOfRow)
        {
            Button button = Ui.MakeButton(text, Theme.Button, 11F);
            button.Bounds = new Rectangle(x, y, 156, 44);
            parent.Controls.Add(button);
            if (endOfRow) y += 52;
            return button;
        }

        #endregion

        #region 채널 선택 / 편집 화면

        private void SelectChannel(int index)
        {
            selected = index;
            for (int i = 0; i < 4; i++)
            {
                Button button = channelButtons[i];
                Color back = i + 1 == index ? Theme.Blue : Theme.Button;
                button.BackColor = back;
                button.FlatAppearance.BorderColor = i + 1 == index ? Theme.Blue : Theme.Border;
            }
            ShowChannel();
        }

        private void ShowChannel()
        {
            CameraChannel channel = app.Channel(selected);
            editor.Subject = Visible && channel.Job != null ? channel.Job.ToolBlock : null;   // 탭이 보일 때만 (위 VisibleChanged 설명)
            HideFileButtons(editor);

            updating = true;
            chkUse.Checked = channel.Recipe.Use;
            txtAnalysisTool.Text = channel.Recipe.ResultsAnalysisToolName ?? "";
            txtDisplayRecord.Text = channel.Recipe.DisplayRecordName ?? "";
            updating = false;

            bool loaded = app.RecipeName != null;
            chkUse.Enabled = loaded;
            txtAnalysisTool.Enabled = loaded;
            txtDisplayRecord.Enabled = loaded;

            string state;
            if (!loaded) state = "레시피를 불러오지 않았습니다 (오른쪽 목록에서 LOAD)";
            else if (channel.Job == null) state = app.RecipeName + " / " + channel.Label + ".vpp 없음 (IMPORT 로 가져오거나 사용을 끄세요)";
            else state = app.RecipeName + " / " + channel.Label + ".vpp" + (channel.Settings.Enabled ? "" : "   (SYSTEM 탭에서 이 채널 사용 안 함)");
            lblJobState.Text = state;
        }

        /// <summary>
        /// 채널 설정을 바꾸면 바로 레시피 설정에 넣는다 (파일에는 SAVE 때 저장)
        /// </summary>
        private void ApplyChannelSettings()
        {
            if (updating || app.RecipeName == null) return;
            ChannelRecipe recipe = app.Channel(selected).Recipe;
            bool useChanged = recipe.Use != chkUse.Checked;
            recipe.Use = chkUse.Checked;
            recipe.ResultsAnalysisToolName = txtAnalysisTool.Text.Trim();
            recipe.DisplayRecordName = txtDisplayRecord.Text.Trim();
            if (useChanged)
            {
                app.WriteLog(selected, "RECIPE: 사용 " + (recipe.Use ? "켬" : "끔") + " (SAVE 해야 레시피에 저장됩니다)");
                app.NotifyRecipeSettingsChanged();
            }
        }

        private void OnRecipeChanged()
        {
            ShowChannel();
            RefreshList();
        }

        /// <summary>[안전] ToolBlock 을 정리하기 전에 편집 화면 연결을 먼저 끊는다.</summary>
        private void OnRecipeUnloading()
        {
            editor.Subject = null;
        }

        /// <summary>
        /// 편집 화면 툴바에서 숨길 버튼 (툴팁 문구 기준, 한글/영문)
        /// [안전] 열기 / 저장 / 다른 이름으로 저장은 숨긴다. 편집 화면 자체 저장은 레시피 저장(임시 파일 → 교체 → .bak)을 거치지 않기 때문.
        /// </summary>
        private static readonly string[] HiddenButtonTips = { "열기", "저장", "다른 이름으로 저장", "Open", "Save", "Save As" };

        private void HideFileButtons(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                ToolBar toolBar = child as ToolBar;
                if (toolBar != null)
                {
                    foreach (ToolBarButton button in toolBar.Buttons)
                    {
                        if (IsHiddenButton(button.ToolTipText)) button.Visible = false;
                    }
                }
                HideFileButtons(child);
            }
        }

        private static bool IsHiddenButton(string toolTipText)
        {
            string tip = (toolTipText ?? "").Trim();
            foreach (string hidden in HiddenButtonTips)
            {
                if (tip.Equals(hidden, StringComparison.OrdinalIgnoreCase)) return true;
                if (tip.StartsWith(hidden + " ", StringComparison.OrdinalIgnoreCase)) return true;
                if (tip.StartsWith(hidden + "(", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        #endregion

        #region 레시피 목록

        private void RefreshList()
        {
            List<string> names = MultiRecipeManager.GetNames(app.System.RecipePath);
            listRecipe.Items.Clear();
            foreach (string name in names) listRecipe.Items.Add(name);
            if (app.RecipeName != null) listRecipe.SelectedItem = app.RecipeName;
        }

        private string SelectedName()
        {
            string name = listRecipe.SelectedItem as string;
            if (name == null) MessageBox.Show("목록에서 레시피를 고르세요.", "RECIPE");
            return name;
        }

        private string AskNewName(string title, string defaultName)
        {
            string name = MultiRecipeManager.CleanName(Interaction.InputBox("레시피 이름을 입력하세요. (폴더 이름이 됩니다)", title, defaultName));
            if (name.Length == 0) return null;   // 취소

            string problem = MultiRecipeManager.CheckName(app.System.RecipePath, name);
            if (problem != null)
            {
                MessageBox.Show(problem, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            return name;
        }

        #endregion

        #region 버튼

        private void LoadSelected()
        {
            string name = SelectedName();
            if (name == null) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                app.LoadRecipe(name);
            }
            catch (Exception ex)
            {
                app.WriteLog("레시피 불러오기 실패: " + ex.Message, LogKind.Ng);
                MessageBox.Show("레시피를 불러올 수 없습니다:\n" + ex.Message, "LOAD", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void btnNew_Click(object sender, EventArgs e)
        {
            string name = AskNewName("NEW", "");
            if (name == null) return;

            try
            {
                MultiRecipeManager.Create(app.System.RecipePath, name);
                app.WriteLog("RECIPE: '" + name + "' 새로 만듦 (CAM1~4 빈 Job: InputImage / Result 포함)");
                RefreshList();
                listRecipe.SelectedItem = name;
            }
            catch (Exception ex)
            {
                MessageBox.Show("만들 수 없습니다:\n" + ex.Message, "NEW", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (MessageBox.Show("'" + name + "' 을(를) 지금 불러올까요?", "NEW", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) LoadSelected();
        }

        private void btnCopy_Click(object sender, EventArgs e)
        {
            string source = SelectedName();
            if (source == null) return;

            string name = AskNewName("COPY", source + "_copy");
            if (name == null) return;

            try
            {
                MultiRecipeManager.Copy(app.System.RecipePath, source, name);
                app.WriteLog("RECIPE: '" + source + "' → '" + name + "' 복사");
                RefreshList();
                listRecipe.SelectedItem = name;
            }
            catch (Exception ex)
            {
                MessageBox.Show("복사할 수 없습니다:\n" + ex.Message, "COPY", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            if (app.RecipeName == null)
            {
                MessageBox.Show("불러온 레시피가 없습니다.", "SAVE");
                return;
            }

            DialogResult answer = MessageBox.Show("'" + app.RecipeName + "' 에 저장할까요?\n(CAM1~4.vpp 와 recipe.xml. 이전 파일은 .bak 으로 남습니다)", "SAVE",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                app.SaveRecipe();
                MessageBox.Show("저장되었습니다: " + app.RecipeName, "SAVE", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                app.WriteLog("레시피 저장 실패: " + ex.Message, LogKind.Ng);
                MessageBox.Show("저장 중 오류:\n" + ex.Message + "\n\n원본 파일은 변경되지 않았습니다.", "SAVE", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void btnSaveAs_Click(object sender, EventArgs e)
        {
            if (app.RecipeName == null)
            {
                MessageBox.Show("불러온 레시피가 없습니다.", "SAVE AS");
                return;
            }

            string name = AskNewName("SAVE AS", app.RecipeName + "_new");
            if (name == null) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                app.SaveRecipeAs(name);
                RefreshList();
                MessageBox.Show("저장되었습니다: " + name + "\n(지금 레시피가 '" + name + "' 으로 바뀌었습니다)", "SAVE AS", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                app.WriteLog("레시피 저장 실패: " + ex.Message, LogKind.Ng);
                MessageBox.Show("저장 중 오류:\n" + ex.Message, "SAVE AS", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void btnDelete_Click(object sender, EventArgs e)
        {
            string name = SelectedName();
            if (name == null) return;

            if (string.Equals(name, app.RecipeName, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("현재 불러온 레시피는 삭제할 수 없습니다.", "DELETE", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DialogResult answer = MessageBox.Show("'" + name + "' 레시피를 삭제할까요?\n(CAM1~4.vpp, .bak, recipe.xml)\n삭제하면 되돌릴 수 없습니다.", "DELETE",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            try
            {
                bool folderRemoved = MultiRecipeManager.Delete(app.System.RecipePath, name);
                app.WriteLog("RECIPE: '" + name + "' 삭제", LogKind.Warning);
                RefreshList();
                if (!folderRemoved)
                {
                    MessageBox.Show("레시피 파일은 지웠지만, 폴더에 다른 파일이 있어서 폴더는 남겼습니다.\n" +
                                    MultiRecipeManager.FolderOf(app.System.RecipePath, name), "DELETE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("삭제할 수 없습니다:\n" + ex.Message, "DELETE", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// IMPORT: VProSTD 레시피 .vpp 를 목록에서 고른 레시피의, 왼쪽에서 고른 채널(CAMn)로 가져온다.
        /// 지금 불러온 레시피면 가져온 뒤 다시 불러온다 (저장하지 않은 변경은 사라짐).
        /// </summary>
        private void btnImport_Click(object sender, EventArgs e)
        {
            string name = SelectedName();
            if (name == null) return;

            string source;
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "가져올 VProSTD 레시피 (.vpp) → '" + name + "' / CAM" + selected;
                dialog.Filter = "VisionPro ToolBlock (*.vpp)|*.vpp";
                if (dialog.ShowDialog() != DialogResult.OK) return;
                source = dialog.FileName;
            }

            bool isLoaded = string.Equals(name, app.RecipeName, StringComparison.OrdinalIgnoreCase);
            string question = Path.GetFileName(source) + " 을(를) '" + name + "' 의 CAM" + selected + " 으로 가져올까요?\n" +
                              "(지금 CAM" + selected + ".vpp 가 있으면 .bak 으로 남습니다)";
            if (isLoaded) question += "\n\n지금 불러온 레시피입니다. 가져온 뒤 다시 불러오므로 저장하지 않은 변경은 사라집니다.";
            if (MessageBox.Show(question, "IMPORT", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                List<string> notes = MultiRecipeManager.Import(app.System.RecipePath, name, selected, source);
                app.WriteLog(selected, "RECIPE: IMPORT " + Path.GetFileName(source) + " → '" + name + "' CAM" + selected);
                foreach (string note in notes) app.WriteLog(selected, "RECIPE: " + note, LogKind.Warning);
                RefreshList();
                if (isLoaded) app.LoadRecipe(name);
            }
            catch (Exception ex)
            {
                MessageBox.Show("가져올 수 없습니다:\n" + ex.Message, "IMPORT", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        #endregion
    }
}
