using Cognex.VisionPro;
using Cognex.VisionPro.Display;
using Cognex.VisionPro.ImageFile;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ThreadTest
{
    /// <summary>
    /// 0단계 시험 화면. 컨트롤은 디자이너 없이 코드로 만든다.
    ///
    /// 시험 목록 (카메라 1대)
    ///   A  화면 스레드에서 열고, 화면 스레드에서 취득            → 기준 시간 (VProSTD 방식)
    ///   B  화면 스레드에서 열고, 작업 스레드에서 취득            → 시간, 화면 끊김
    ///   C  B 와 같고, 취득 중에 화면 스레드를 3초 막음            → 취득이 화면 스레드를 기다리는지 (핵심)
    ///   D  전용 스레드(MTA / STA)에서 열고 취득, 화면 3초 막음   → 채널 전용 스레드 방식이 되는지
    ///   E  StartAcquire 티켓 / CompleteAcquire / Flush           → 이전 요청 이미지가 남는지
    ///   F  숨긴/가린 Display 로 결과 이미지 만들기               → 확대 화면 구조 (카메라 필요 없음)
    /// </summary>
    public class TestForm : Form
    {
        private const int WorkerDurationMs = 5000;   // B, C, D 취득 반복 시간
        private const int BlockAfterMs = 1000;       // 취득 시작 후 화면 스레드를 막기 시작하는 때
        private const int BlockMs = 3000;            // 화면 스레드를 막는 시간
        private const int CountA = 20;               // A 취득 횟수

        private readonly string _displayTestImage;   // /displaytest 로 실행했을 때 이미지 파일

        // 카메라
        private CogFrameGrabbers _frameGrabbers;
        private readonly List<string> _serials = new List<string>();
        private ICogAcqFifo _uiFifo;                  // 화면 스레드에서 연 카메라 (A, B, C, E)
        private bool _cameraUsed;                     // 카메라를 검색/연결했으면 종료 시 해제
        private bool _busy;

        // 화면 반응 측정 (B): 15ms 마다 Tick, 가장 긴 간격을 기록
        private System.Windows.Forms.Timer _heartbeat;
        private readonly Stopwatch _heartbeatClock = Stopwatch.StartNew();
        private double _lastTickMs;
        private double _maxGapMs;

        private readonly List<string> _summary = new List<string>();

        // 화면
        private ComboBox cboCamera;
        private Button btnSearch, btnConnect, btnRelease;
        private Button btnA, btnB, btnC, btnDMta, btnDSta, btnE, btnF, btnG, btnH, btnAll, btnSummary;
        private TextBox txtLog;
        private Panel panelDisplay;
        private CogRecordDisplay display;
        private Panel panelCover;
        private readonly List<Button> _testButtons = new List<Button>();

        public TestForm(string displayTestImage)
        {
            _displayTestImage = displayTestImage;
            BuildControls();

            TestLog.LineAdded += OnLogLine;
            Shown += TestForm_Shown;
            FormClosing += TestForm_FormClosing;

            _heartbeat = new System.Windows.Forms.Timer();
            _heartbeat.Interval = 15;
            _heartbeat.Tick += (s, e) =>
            {
                double now = _heartbeatClock.Elapsed.TotalMilliseconds;
                double gap = now - _lastTickMs;
                if (_lastTickMs > 0 && gap > _maxGapMs) _maxGapMs = gap;
                _lastTickMs = now;
            };
            _heartbeat.Start();
        }

        #region 화면 만들기

        private void BuildControls()
        {
            Text = "VProSTD_MultiCAM 0단계 - 카메라 스레드 시험";
            Font = new Font("Malgun Gothic", 9F);
            ClientSize = new Size(1280, 760);
            StartPosition = FormStartPosition.CenterScreen;

            FlowLayoutPanel top = new FlowLayoutPanel();
            top.Dock = DockStyle.Top;
            top.Height = 76;
            top.Padding = new Padding(6);

            cboCamera = new ComboBox();
            cboCamera.DropDownStyle = ComboBoxStyle.DropDownList;
            cboCamera.Width = 280;
            btnSearch = MakeButton("SEARCH", btnSearch_Click, false);
            btnConnect = MakeButton("CONNECT (화면 스레드)", btnConnect_Click, false);
            btnRelease = MakeButton("연결 닫기", btnRelease_Click, false);
            btnA = MakeButton("A 화면 스레드 취득", btnA_Click, true);
            btnB = MakeButton("B 작업 스레드 취득", btnB_Click, true);
            btnC = MakeButton("C 작업 스레드 + 화면 막기", btnC_Click, true);
            btnDMta = MakeButton("D 전용 스레드(MTA)", (s, e) => RunGuarded(() => TestDAsync(ApartmentState.MTA)), true);
            btnDSta = MakeButton("D 전용 스레드(STA)", (s, e) => RunGuarded(() => TestDAsync(ApartmentState.STA)), true);
            btnE = MakeButton("E 티켓 / Flush", btnE_Click, true);
            btnF = MakeButton("F 숨긴 Display", btnF_Click, true);
            btnAll = MakeButton("전체 시험 (A→F)", btnAll_Click, true);
            btnSummary = MakeButton("요약", (s, e) => WriteSummary(), false);

            btnG = MakeButton("G 카메라 설정 확인", (s, e) => RunGuarded(TestGAsync), true);
            btnH = MakeButton("H 트리거 방식 비교", (s, e) => RunGuarded(TestHAsync), true);

            top.Controls.AddRange(new Control[] { cboCamera, btnSearch, btnConnect, btnRelease, btnA, btnB, btnC, btnDMta, btnDSta, btnE, btnF, btnAll, btnG, btnH, btnSummary });

            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Both;
            txtLog.WordWrap = false;
            txtLog.Dock = DockStyle.Fill;
            txtLog.Font = new Font("Consolas", 9F);

            // 오른쪽: 시험 F 용 Display 와 그 위를 덮는 패널
            panelDisplay = new Panel();
            panelDisplay.Dock = DockStyle.Right;
            panelDisplay.Width = 420;

            display = new CogRecordDisplay();
            display.Dock = DockStyle.Fill;
            panelDisplay.Controls.Add(display);

            panelCover = new Panel();
            panelCover.Dock = DockStyle.Fill;
            panelCover.BackColor = Color.DimGray;
            panelCover.Visible = false;
            panelDisplay.Controls.Add(panelCover);

            Controls.Add(txtLog);
            Controls.Add(panelDisplay);
            Controls.Add(top);
        }

        private Button MakeButton(string text, EventHandler click, bool isTest)
        {
            Button button = new Button();
            button.Text = text;
            button.AutoSize = true;
            button.Height = 28;
            button.Click += click;
            if (isTest) _testButtons.Add(button);
            return button;
        }

        private void OnLogLine(string line)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                // [중요] 작업 스레드는 화면을 기다리지 않는다 (BeginInvoke). 화면이 막혀 있어도 시험이 멈추지 않게.
                try { BeginInvoke(new Action<string>(AppendLine), line); } catch { }
            }
            else
            {
                AppendLine(line);
            }
        }

        private void AppendLine(string line)
        {
            txtLog.AppendText(line + "\r\n");
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            foreach (Button button in _testButtons) button.Enabled = !busy;
            btnSearch.Enabled = !busy;
            btnConnect.Enabled = !busy;
            btnRelease.Enabled = !busy;
        }

        /// <summary>
        /// 시험 하나를 실행: 버튼을 막고, 예외는 기록하고, 끝나면 버튼을 푼다.
        /// </summary>
        private async void RunGuarded(Func<Task> test)
        {
            if (_busy) return;
            SetBusy(true);
            try
            {
                await test();
            }
            catch (Exception ex)
            {
                TestLog.Write("[오류] " + ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        #endregion

        #region 시작 / 종료

        private void TestForm_Shown(object sender, EventArgs e)
        {
            TestLog.Write("ThreadTest 시작. 화면 " + AcqTests.ThreadText() + ", 기록 파일: " + TestLog.FilePath);
            TestLog.Write(".NET " + Environment.Version + ", 64비트=" + Environment.Is64BitProcess + ", CPU 코어 " + Environment.ProcessorCount);

            if (_displayTestImage != null) RunDisplayTestAndExit();
        }

        /// <summary>
        /// /displaytest 모드: 이미지 파일로 시험 F 만 하고 끝낸다 (카메라를 건드리지 않음)
        /// </summary>
        private void RunDisplayTestAndExit()
        {
            try
            {
                ICogImage image = LoadImageFile(_displayTestImage);
                DisplayTest(image);
            }
            catch (Exception ex)
            {
                TestLog.Write("[오류] 시험 F: " + ex.Message);
            }
            WriteSummary();
            Close();
        }

        private void TestForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_busy)
            {
                MessageBox.Show("시험 중입니다. 끝난 뒤 닫으세요.");
                e.Cancel = true;
                return;
            }

            _heartbeat.Stop();
            ReleaseUiFifo();
            // [안전] 카메라를 검색/연결했으면 반드시 해제 (안 하면 종료 시 R6025)
            if (_cameraUsed) AcqTests.ReleaseCameras();
            TestLog.Write("ThreadTest 종료");
            TestLog.LineAdded -= OnLogLine;
        }

        #endregion

        #region 카메라 검색 / 연결

        private void btnSearch_Click(object sender, EventArgs e)
        {
            try
            {
                _cameraUsed = true;   // 검색만 해도 드라이버가 열린다 → 종료 시 해제
                _frameGrabbers = new CogFrameGrabbers();
                cboCamera.Items.Clear();
                _serials.Clear();
                foreach (ICogFrameGrabber frameGrabber in _frameGrabbers)
                {
                    cboCamera.Items.Add(frameGrabber.Name + " (" + frameGrabber.SerialNumber + ")");   // 화면에만 시리얼 표시
                    _serials.Add(frameGrabber.SerialNumber);
                }
                if (cboCamera.Items.Count > 0) cboCamera.SelectedIndex = 0;
                TestLog.Write("SEARCH: 카메라 " + _serials.Count + " 대");
                TestLog.Write("  " + AcqTests.Describe("CogFrameGrabbers", _frameGrabbers));
            }
            catch (Exception ex)
            {
                TestLog.Write("[오류] SEARCH: " + ex.Message);
            }
        }

        private string SelectedSerial()
        {
            if (cboCamera.SelectedIndex < 0) throw new InvalidOperationException("SEARCH 후 카메라를 고르세요.");
            return _serials[cboCamera.SelectedIndex];
        }

        private void btnConnect_Click(object sender, EventArgs e)
        {
            try
            {
                ConnectUiFifo();
            }
            catch (Exception ex)
            {
                TestLog.Write("[오류] CONNECT: " + ex.Message);
            }
        }

        /// <summary>
        /// 화면 스레드에서 카메라 열기 (VProSTD 와 같은 방식)
        /// </summary>
        private void ConnectUiFifo()
        {
            ReleaseUiFifo();
            if (_frameGrabbers == null) throw new InvalidOperationException("SEARCH 를 먼저 누르세요.");

            ICogFrameGrabber frameGrabber = AcqTests.FindBySerial(_frameGrabbers, SelectedSerial());
            Stopwatch watch = Stopwatch.StartNew();
            _uiFifo = AcqTests.OpenFifo(frameGrabber);
            TestLog.Write("CONNECT (화면 " + AcqTests.ThreadText() + "): " + frameGrabber.Name + " / " + _uiFifo.VideoFormat +
                          " / " + watch.ElapsedMilliseconds + " ms");
            TestLog.Write("  " + AcqTests.Describe("FrameGrabber", frameGrabber));
            TestLog.Write("  " + AcqTests.Describe("AcqFifo", _uiFifo));

            // 연결 직후 첫 취득은 느릴 수 있어 한 번 버린다
            List<AcqSample> warmUp = AcqTests.AcquireLoop(_uiFifo, Stopwatch.StartNew(), 100000, 1);
            TestLog.Write("  시험 취득 1회: " + AcqTests.Stats(warmUp));
        }

        private void btnRelease_Click(object sender, EventArgs e)
        {
            ReleaseUiFifo();
        }

        private void ReleaseUiFifo()
        {
            if (_uiFifo == null) return;
            AcqTests.Release(_uiFifo);
            _uiFifo = null;
            TestLog.Write("화면 스레드 연결 닫음");
        }

        private ICogAcqFifo RequireUiFifo()
        {
            if (_uiFifo == null) ConnectUiFifo();
            return _uiFifo;
        }

        #endregion

        #region 시험 A ~ E

        private void btnA_Click(object sender, EventArgs e) { RunGuarded(TestAAsync); }
        private void btnB_Click(object sender, EventArgs e) { RunGuarded(TestBAsync); }
        private void btnC_Click(object sender, EventArgs e) { RunGuarded(TestCAsync); }
        private void btnE_Click(object sender, EventArgs e) { RunGuarded(TestEAsync); }
        private void btnF_Click(object sender, EventArgs e) { RunGuarded(TestFAsync); }

        private Task TestAAsync()
        {
            ICogAcqFifo fifo = RequireUiFifo();
            TestLog.Write("=== 시험 A: 화면 스레드에서 취득 " + CountA + "회 ===");
            List<AcqSample> samples = AcqTests.AcquireLoop(fifo, Stopwatch.StartNew(), 100000, CountA);
            string stats = AcqTests.Stats(samples);
            TestLog.Write("  " + stats);
            _summary.Add("A 화면 스레드 취득: " + stats);
            return Task.FromResult(true);
        }

        private async Task TestBAsync()
        {
            ICogAcqFifo fifo = RequireUiFifo();
            TestLog.Write("=== 시험 B: 작업 스레드에서 취득 " + (WorkerDurationMs / 1000) + "초 (화면은 자유) ===");

            _maxGapMs = 0;
            _lastTickMs = 0;
            Stopwatch clock = Stopwatch.StartNew();
            List<AcqSample> samples = await Task.Run(() => AcqTests.AcquireLoop(fifo, clock, WorkerDurationMs, 100000));
            double maxGap = _maxGapMs;

            string stats = AcqTests.Stats(samples);
            string uiText = "화면 Tick 최대 간격 " + maxGap.ToString("0") + " ms" + (maxGap > 200 ? " → 화면이 끊김" : " → 화면 정상");
            TestLog.Write("  " + stats);
            TestLog.Write("  " + uiText);
            _summary.Add("B 작업 스레드 취득: " + stats + " / " + uiText);
        }

        private async Task TestCAsync()
        {
            ICogAcqFifo fifo = RequireUiFifo();
            TestLog.Write("=== 시험 C: 작업 스레드 취득 중 화면 스레드를 " + (BlockMs / 1000) + "초 막음 ===");

            Stopwatch clock = Stopwatch.StartNew();
            Task<List<AcqSample>> work = Task.Run(() => AcqTests.AcquireLoop(fifo, clock, WorkerDurationMs, 100000));

            await Task.Delay(BlockAfterMs);
            double blockStart = clock.Elapsed.TotalMilliseconds;
            AcqTests.BusyBlock(BlockMs);
            double blockEnd = clock.Elapsed.TotalMilliseconds;

            List<AcqSample> samples = await work;
            string stats = AcqTests.Stats(samples);
            string judge = AcqTests.JudgeBlock(samples, blockStart, blockEnd);
            TestLog.Write("  " + stats);
            TestLog.Write("  " + judge);
            _summary.Add("C 화면 스레드에서 연 카메라: " + judge);
        }

        /// <summary>
        /// 시험 D: 전용 스레드에서 카메라를 새로 열어 시험. 같은 카메라를 두 번 열지 않도록 화면 스레드 연결은 먼저 닫는다.
        /// </summary>
        private async Task TestDAsync(ApartmentState apartment)
        {
            string serial = SelectedSerial();
            ReleaseUiFifo();
            _cameraUsed = true;
            TestLog.Write("=== 시험 D: 전용 스레드(" + apartment + ")에서 열고 취득, 화면 스레드 " + (BlockMs / 1000) + "초 막음 ===");

            Stopwatch clock = Stopwatch.StartNew();
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>();
            Task<DedicatedResult> work = AcqTests.RunOnDedicatedThread(apartment, serial, clock, WorkerDurationMs, started);

            double blockStart = 0;
            double blockEnd = 0;
            if (await started.Task)
            {
                await Task.Delay(BlockAfterMs);
                blockStart = clock.Elapsed.TotalMilliseconds;
                AcqTests.BusyBlock(BlockMs);
                blockEnd = clock.Elapsed.TotalMilliseconds;
            }

            DedicatedResult result = await work;
            if (result.Error != null)
            {
                TestLog.Write("  실패: " + result.Error);
                _summary.Add("D " + apartment + " 전용 스레드: 실패 - " + result.Error);
                return;
            }

            string stats = AcqTests.Stats(result.Samples);
            string judge = AcqTests.JudgeBlock(result.Samples, blockStart, blockEnd);
            TestLog.Write("  " + stats);
            TestLog.Write("  " + judge);
            _summary.Add("D " + apartment + " 전용 스레드: 열기 " + result.OpenMs.ToString("0") + " ms, " + stats + " / " + judge);
        }

        private async Task TestEAsync()
        {
            ICogAcqFifo fifo = RequireUiFifo();
            TestLog.Write("=== 시험 E: StartAcquire 티켓 / CompleteAcquire / Flush (작업 스레드) ===");
            await Task.Run(() => AcqTests.TicketTest(fifo));
            _summary.Add("E 티켓 / Flush: 위 기록의 'Flush 후 상태' 와 '두 번째만 완료한 뒤 상태' 를 확인");
        }

        /// <summary>
        /// 시험 G: 취득이 오래 걸리는 원인 찾기 (전체 시험에는 넣지 않음. 카메라 설정을 잠깐 바꿨다가 되돌림)
        /// </summary>
        private async Task TestGAsync()
        {
            ICogAcqFifo fifo = RequireUiFifo();
            TestLog.Write("=== 시험 G: 카메라 설정 확인 (바꾼 값은 끝나면 되돌림) ===");
            await Task.Run(() => AcqTests.CameraSettingsTest(fifo));
            _summary.Add("G 카메라 설정: 위 기록의 G2(기준)와 G3~G6 시간 비교");
        }

        /// <summary>
        /// 시험 H: 트리거 방식 비교 (전체 시험에는 넣지 않음. 트리거 설정을 잠깐 바꿨다가 되돌림)
        /// </summary>
        private async Task TestHAsync()
        {
            ICogAcqFifo fifo = RequireUiFifo();
            TestLog.Write("=== 시험 H: 트리거 방식 비교 (바꾼 값은 끝나면 되돌림) ===");
            await Task.Run(() => AcqTests.TriggerModeTest(fifo));
            _summary.Add("H 트리거 방식: 위 기록의 H1(FreeRun)·H2(카메라 소프트웨어 트리거) 시간을 시험 G 의 G2(약 400ms)와 비교");
        }

        #endregion

        #region 시험 F (숨긴 Display)

        private Task TestFAsync()
        {
            ICogImage image = AcqTests.LastImage;
            if (image == null)
            {
                OpenFileDialog dialog = new OpenFileDialog();
                dialog.Filter = "이미지|*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff;*.idb|모든 파일|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return Task.FromResult(false);
                image = LoadImageFile(dialog.FileName);
            }
            DisplayTest(image);
            return Task.FromResult(true);
        }

        private static ICogImage LoadImageFile(string path)
        {
            CogImageFile imageFile = new CogImageFile();
            try
            {
                imageFile.Open(path, CogImageFileModeConstants.Read);
                if (imageFile.Count == 0) throw new InvalidOperationException("이미지가 없는 파일입니다.");
                return imageFile[0];
            }
            finally
            {
                imageFile.Close();
            }
        }

        /// <summary>
        /// 같은 Display 를 ① 보이는 상태 ② 다른 패널로 가린 상태 ③ Visible=false 상태에서
        /// CreateContentBitmap 으로 결과 이미지를 만들어 ① 과 같은지 비교한다. (화면 스레드에서만)
        /// </summary>
        private void DisplayTest(ICogImage image)
        {
            TestLog.Write("=== 시험 F: 숨긴/가린 Display 로 결과 이미지 만들기 (" + image.Width + "x" + image.Height + ") ===");

            display.StaticGraphics.Clear();
            display.Image = image;
            CogRectangle rect = new CogRectangle();
            rect.SetXYWidthHeight(image.Width * 0.25, image.Height * 0.25, image.Width * 0.5, image.Height * 0.5);
            rect.Color = CogColorConstants.Red;
            rect.LineWidthInScreenPixels = 5;
            display.StaticGraphics.Add(rect, "test");   // 그래픽도 결과 이미지에 들어가는지 보기 위해
            display.Fit(true);
            Application.DoEvents();

            Bitmap shown = CaptureContent("① 보임");

            panelCover.Visible = true;
            panelCover.BringToFront();
            Application.DoEvents();
            Bitmap covered = CaptureContent("② 가림");
            panelCover.Visible = false;

            display.Visible = false;
            Application.DoEvents();
            Bitmap hidden = CaptureContent("③ 숨김(Visible=false)");
            display.Visible = true;
            Application.DoEvents();

            string coveredJudge = Compare(shown, covered);
            string hiddenJudge = Compare(shown, hidden);
            TestLog.Write("  ② 가림 vs ① 보임: " + coveredJudge);
            TestLog.Write("  ③ 숨김 vs ① 보임: " + hiddenJudge);
            _summary.Add("F Display 가림: " + coveredJudge + " / 숨김: " + hiddenJudge);

            if (shown != null) shown.Dispose();
            if (covered != null) covered.Dispose();
            if (hidden != null) hidden.Dispose();
        }

        private Bitmap CaptureContent(string label)
        {
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                Image content = display.CreateContentBitmap(CogDisplayContentBitmapConstants.Image, null, 0);
                if (content == null)
                {
                    TestLog.Write("  " + label + ": 결과 없음 (null)");
                    return null;
                }
                Bitmap bitmap = new Bitmap(content);
                content.Dispose();
                TestLog.Write("  " + label + ": " + bitmap.Width + "x" + bitmap.Height + ", " + watch.Elapsed.TotalMilliseconds.ToString("0.0") +
                              " ms, " + Describe(bitmap));
                return bitmap;
            }
            catch (Exception ex)
            {
                TestLog.Write("  " + label + ": 실패 - " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 그림 요약: 64x64 점을 뽑은 평균 밝기, 빨간 사각형 윗변(높이 1/4 근처 가로줄)의 빨간 점 수 (그래픽이 들어갔는지)
        /// </summary>
        private static string Describe(Bitmap bitmap)
        {
            long sum = 0;
            int count = 0;
            for (int iy = 0; iy < 64; iy++)
            {
                for (int ix = 0; ix < 64; ix++)
                {
                    Color c = bitmap.GetPixel(ix * (bitmap.Width - 1) / 63, iy * (bitmap.Height - 1) / 63);
                    sum += (c.R + c.G + c.B) / 3;
                    count++;
                }
            }

            // 사각형 윗변은 y = 높이/4, x = 너비/4 ~ 3/4. 선 두께를 생각해 위아래 8줄을 본다
            int red = 0;
            int top = bitmap.Height / 4;
            for (int y = Math.Max(0, top - 8); y <= Math.Min(bitmap.Height - 1, top + 8); y++)
            {
                for (int x = bitmap.Width / 4; x < bitmap.Width * 3 / 4; x += 4)
                {
                    Color c = bitmap.GetPixel(x, y);
                    if (c.R > 200 && c.G < 80 && c.B < 80) red++;
                }
            }
            return "평균 밝기 " + (sum / count) + ", 사각형 윗변 빨간 점 " + red + (red > 0 ? " (그래픽 있음)" : " (그래픽 없음)");
        }

        /// <summary>
        /// 두 그림 비교: 크기와 뽑은 점(128x128)이 모두 같으면 "같음"
        /// </summary>
        private static string Compare(Bitmap a, Bitmap b)
        {
            if (a == null) return "비교 불가 (① 실패)";
            if (b == null) return "다름 - 만들지 못함";
            if (a.Width != b.Width || a.Height != b.Height) return "다름 - 크기 " + b.Width + "x" + b.Height;

            int diff = 0;
            for (int iy = 0; iy < 128; iy++)
            {
                for (int ix = 0; ix < 128; ix++)
                {
                    int x = ix * (a.Width - 1) / 127;
                    int y = iy * (a.Height - 1) / 127;
                    if (a.GetPixel(x, y) != b.GetPixel(x, y)) diff++;
                }
            }
            if (diff == 0) return "같음 (정상)";
            return "다름 - 점 " + diff + "/16384 개 다름";
        }

        #endregion

        #region 전체 / 요약

        private void btnAll_Click(object sender, EventArgs e)
        {
            RunGuarded(async () =>
            {
                await RunStep("A", TestAAsync);
                await RunStep("B", TestBAsync);
                await RunStep("C", TestCAsync);
                await RunStep("E", TestEAsync);
                await RunStep("D MTA", () => TestDAsync(ApartmentState.MTA));
                await RunStep("D STA", () => TestDAsync(ApartmentState.STA));
                await RunStep("F", TestFAsync);
                WriteSummary();
            });
        }

        /// <summary>
        /// 전체 시험 중 한 단계가 실패해도 다음 단계로 넘어간다
        /// </summary>
        private static async Task RunStep(string name, Func<Task> step)
        {
            try
            {
                await step();
            }
            catch (Exception ex)
            {
                TestLog.Write("[오류] 시험 " + name + ": " + ex.Message);
            }
        }

        private void WriteSummary()
        {
            TestLog.Write("=== 요약 ===");
            foreach (string line in _summary) TestLog.Write("  " + line);
            TestLog.Write("기록 파일: " + TestLog.FilePath);
        }

        #endregion
    }
}
