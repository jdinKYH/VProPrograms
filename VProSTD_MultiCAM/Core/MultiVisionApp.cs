using Cognex.VisionPro;
using Cognex.VisionPro.ToolBlock;
using System;
using System.Collections.Generic;
using System.IO;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 4카메라 프로그램의 중심: 설정 / 레시피(Job 4개) / 채널 4개 / 기록을 한곳에서 관리한다. 화면 코드는 없다.
    /// (AUTO RUN·RUN ONCE 진행은 3단계 RunCoordinator 가 맡는다)
    ///
    /// 스레드
    ///   - 레시피 불러오기·저장, 설정 저장은 화면 스레드에서 부른다.
    ///   - 카메라 연결(ConnectChannels)은 작업 스레드에서 불러도 된다 (0단계 시험: 화면 멈춤 없이 연결하기 위해).
    ///   - WriteLog, LogAdded, ChannelChanged 는 어느 스레드에서나 올 수 있다 → 화면은 BeginInvoke 로 받는다.
    /// </summary>
    public class MultiVisionApp
    {
        public SystemSettings System { get; private set; }
        public ResultLogger Logger { get; private set; }

        /// <summary>채널 4개. Channels[0] = CAM1</summary>
        public CameraChannel[] Channels { get; private set; }

        // 현재 레시피 (불러오지 않았으면 RecipeName 이 null)
        public string RecipeName { get; private set; }
        public MultiRecipeSettings Recipe { get; private set; }

        // AUTO RUN 중인지 (중에는 탭 이동, 레시피 변경, 종료를 막는다)
        public bool IsAutoRunning;

        // 카메라를 검색/연결한 적이 있는지 → 종료 시 카메라 해제
        private bool _cameraUsed;

        // ----- 화면에 알리는 이벤트 -----
        public event Action<string, LogKind> LogAdded;     // Log 한 줄 (어느 스레드에서나)
        public event Action RecipeChanged;                 // 레시피를 불러옴 / 닫음 / 이름 바뀜
        public event Action RecipeUnloading;               // 레시피를 닫기 직전 (편집 화면 연결을 먼저 끊기 위해)
        public event Action<int> ChannelChanged;           // 채널(1~4) 연결 상태 바뀜 (어느 스레드에서나)
        public event Action SystemChanged;                 // SYSTEM 탭 설정 저장
        public event Action RecipeSettingsChanged;         // 레시피 채널 설정(사용 등)이 바뀜 (아직 저장 전)

        // 예/아니오 확인 창, 알림 창 (화면에서 MessageBox 로 연결해 준다)
        public Func<string, bool> Confirm = message => true;
        public Action<string> Warn = message => { };

        public MultiVisionApp() : this(SystemSettings.Load())
        {
        }

        /// <summary>설정을 직접 넘긴다 (시험용: SystemSettings.LoadAt)</summary>
        public MultiVisionApp(SystemSettings settings)
        {
            System = settings;
            System.EnsureChannels();
            Logger = new ResultLogger(System);
            Recipe = MultiRecipeManager.NewSettings();

            Channels = new CameraChannel[SystemSettings.ChannelCount];
            for (int i = 0; i < Channels.Length; i++)
            {
                Channels[i] = new CameraChannel(i + 1, System.Channels[i], Recipe.Channels[i]);
            }
        }

        /// <summary>채널 번호(1~4)로 찾기</summary>
        public CameraChannel Channel(int index)
        {
            return Channels[index - 1];
        }

        public bool FileMode
        {
            get { return Recipe.FileMode; }
            set { Recipe.FileMode = value; }
        }

        #region 로그

        /// <summary>
        /// Log 한 줄: 화면에 보내고 파일에도 쓴다. 어느 스레드에서 불러도 된다.
        /// </summary>
        public void WriteLog(string text, LogKind kind = LogKind.Info)
        {
            string error = Logger.WriteLog(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text);

            RaiseLogAdded(text, kind);
            if (error != null) RaiseLogAdded("Log 파일 쓰기 실패: " + error, LogKind.Warning);
        }

        /// <summary>
        /// [안전] 화면 쪽 처리에서 오류가 나도 검사(작업 스레드)로 번지지 않게 막는다. 파일 기록은 이미 끝난 뒤다.
        /// </summary>
        private void RaiseLogAdded(string text, LogKind kind)
        {
            Action<string, LogKind> handler = LogAdded;
            if (handler == null) return;
            try
            {
                handler(text, kind);
            }
            catch
            {
                // 화면 표시 실패는 무시 (Log 파일에는 남아 있음)
            }
        }

        /// <summary>채널 로그: 앞에 [CAMn] 을 붙인다</summary>
        public void WriteLog(int channel, string text, LogKind kind = LogKind.Info)
        {
            WriteLog("[CAM" + channel + "] " + text, kind);
        }

        private void RaiseChannelChanged(int index)
        {
            Action<int> handler = ChannelChanged;
            if (handler == null) return;
            try
            {
                handler(index);
            }
            catch (Exception ex)
            {
                // [안전] 화면 쪽 오류가 연결 작업(작업 스레드일 수 있음)을 멈추지 않게
                Logger.WriteLog(DateTime.Now.ToString("HH:mm:ss.fff") + "  ChannelChanged 처리 오류: " + ex.Message);
            }
        }

        #endregion

        #region 레시피

        /// <summary>
        /// 레시피 불러오기. 성공하면 true. [안전] 4개를 모두 불러온 뒤에만 바꾼다 (하나라도 실패하면 이전 레시피를 그대로 둔다).
        /// 순서: ① 바이트 확인(VisionPro 로 열지 않음) → 경고 ② 임시로 모두 불러오기 ③ 이전 레시피 닫고 교체 ④ 약속 확인 알림
        /// </summary>
        public bool LoadRecipe(string name)
        {
            string folder = MultiRecipeManager.FolderOf(System.RecipePath, name);
            if (!Directory.Exists(folder))
            {
                WriteLog("RECIPE: '" + name + "' 폴더가 없습니다.", LogKind.Ng);
                return false;
            }

            MultiRecipeSettings settings;
            try
            {
                settings = MultiRecipeManager.LoadSettings(MultiRecipeManager.SettingsFileOf(System.RecipePath, name));
            }
            catch (Exception ex)
            {
                WriteLog("RECIPE: '" + name + "' recipe.xml 을 읽을 수 없습니다 - " + ex.Message, LogKind.Ng);
                return false;
            }

            // ① 바이트 확인
            List<string> errors = new List<string>();
            List<string> cameraWarnings = new List<string>();
            bool[] exists = new bool[Channels.Length];
            for (int i = 1; i <= Channels.Length; i++)
            {
                string file = MultiRecipeManager.JobFileOf(System.RecipePath, name, i);
                exists[i - 1] = File.Exists(file);
                if (!exists[i - 1])
                {
                    // 쓰지 않는 채널은 파일이 없어도 된다
                    if (settings.Channel(i).Use) errors.Add("CAM" + i + ".vpp 가 없습니다 (이 채널을 쓰지 않으려면 레시피에서 사용을 끄세요).");
                    continue;
                }

                VppFileInfo info = VppInspector.Inspect(file);
                if (info.Kind != VppKind.ToolBlock && info.Kind != VppKind.Unknown)
                {
                    errors.Add("CAM" + i + ".vpp 가 ToolBlock 파일이 아닙니다: " + info.RootTypeName);
                }
                if (info.HasAcqFifo || info.HasIOSettings) cameraWarnings.Add("CAM" + i + ".vpp");
            }

            if (errors.Count > 0)
            {
                foreach (string error in errors) WriteLog("RECIPE: '" + name + "' " + error, LogKind.Ng);
                Warn("레시피 '" + name + "' 을(를) 불러올 수 없습니다.\n\n" + string.Join("\n", errors.ToArray()));
                return false;
            }

            if (cameraWarnings.Count > 0)
            {
                string message = string.Join(", ", cameraWarnings.ToArray()) + " 에 카메라(AcqFifo) 또는 I/O 설정이 들어 있습니다.\n" +
                                 "불러오면 카메라·I/O 에 연결을 시도합니다.\n" +
                                 "(이 프로그램은 카메라를 CONNECT CAMERA 탭에서 따로 연결하는 것이 원칙입니다.\n" +
                                 " QuickBuild 에서 ToolBlock 안의 AcqFifo 를 지우고 다시 저장하세요)\n\n계속 불러올까요?";
                if (!Confirm(message)) return false;
                _cameraUsed = true;
            }

            // ② 임시로 모두 불러오기
            JobRunner[] jobs = new JobRunner[Channels.Length];
            for (int i = 1; i <= Channels.Length; i++)
            {
                if (!exists[i - 1]) continue;

                string file = MultiRecipeManager.JobFileOf(System.RecipePath, name, i);
                object obj = null;
                try
                {
                    obj = VppFile.Load(file);
                }
                catch (Exception ex)
                {
                    WriteLog(i, "RECIPE: CAM" + i + ".vpp 불러오기 실패 - " + ex.Message, LogKind.Ng);
                }

                CogToolBlock toolBlock = obj as CogToolBlock;
                if (toolBlock == null)
                {
                    if (obj != null)
                    {
                        VppFile.Release(obj);
                        WriteLog(i, "RECIPE: CAM" + i + ".vpp 를 ToolBlock 으로 불러올 수 없습니다.", LogKind.Ng);
                    }
                    // [안전] 하나라도 실패하면 이미 불러온 것을 정리하고 이전 레시피를 그대로 둔다
                    foreach (JobRunner job in jobs)
                    {
                        if (job != null) job.Dispose();
                    }
                    Warn("레시피 '" + name + "' 의 CAM" + i + ".vpp 를 불러올 수 없습니다. 이전 레시피를 그대로 둡니다.");
                    return false;
                }
                jobs[i - 1] = new JobRunner(toolBlock, file);
            }

            // ③ 이전 레시피 닫고 교체 (카메라는 레시피와 따로이므로 연결을 유지한다)
            UnloadRecipe();

            Recipe = settings;
            RecipeName = name;
            for (int i = 0; i < Channels.Length; i++)
            {
                CameraChannel channel = Channels[i];
                channel.Recipe = Recipe.Channels[i];
                JobRunner old = channel.SwapJob(jobs[i]);
                if (old != null) old.Dispose();   // UnloadRecipe 뒤라 보통 null
                RestoreImageSource(channel);
                ApplyExposure(channel);
            }

            System.LastRecipe = name;
            SaveSystemQuietly();
            WriteLog("RECIPE: '" + name + "' 불러옴");

            // ④ 약속 확인 (불러온 상태로 두고 알리기만 한다)
            List<string> problems = new List<string>();
            foreach (CameraChannel channel in Channels)
            {
                if (channel.Job == null)
                {
                    WriteLog(channel.Index, "RECIPE: Job 없음 (사용 안 함)");
                    continue;
                }
                foreach (string problem in channel.Job.CheckContract(channel.Recipe.ResultsAnalysisToolName))
                {
                    WriteLog(channel.Index, "RECIPE: " + problem, LogKind.Warning);
                    if (channel.Recipe.Use) problems.Add(channel.Label + ": " + problem);
                }
                foreach (string error in channel.Job.GetScriptErrors())
                {
                    WriteLog(channel.Index, "RECIPE: 스크립트 오류 - " + error, LogKind.Ng);
                }
            }

            if (RecipeChanged != null) RecipeChanged();

            if (problems.Count > 0)
            {
                Warn("레시피 '" + name + "' 에 검사에 필요한 항목이 없습니다.\n\n" + string.Join("\n", problems.ToArray()) + "\n\n" +
                     "이대로는 그 채널의 검사 결과가 ERROR(NG) 로 나옵니다.\n" +
                     "RECIPE 탭에서 ToolBlock 에 Inputs \"" + JobRunner.InputImageName + "\" (이미지) 와 판정용 CogResultsAnalysisTool 을 추가하고 SAVE 하세요.");
            }
            return true;
        }

        /// <summary>
        /// RECIPE 탭에서 채널 설정(사용 등)을 바꿨을 때 다른 화면에 알린다 (화면 스레드에서).
        /// </summary>
        public void NotifyRecipeSettingsChanged()
        {
            if (RecipeSettingsChanged != null) RecipeSettingsChanged();
        }

        /// <summary>
        /// 현재 레시피 닫기. [안전] 정리 순서: 편집 화면 연결 끊기(RecipeUnloading) → ToolBlock 정리
        /// </summary>
        public void UnloadRecipe()
        {
            if (RecipeName == null && !HasAnyJob()) return;

            if (RecipeUnloading != null) RecipeUnloading();

            Recipe = MultiRecipeManager.NewSettings();
            for (int i = 0; i < Channels.Length; i++)
            {
                JobRunner old = Channels[i].SwapJob(null);
                if (old != null) old.Dispose();
                Channels[i].Recipe = Recipe.Channels[i];
            }
            RecipeName = null;

            if (RecipeChanged != null) RecipeChanged();
        }

        private bool HasAnyJob()
        {
            foreach (CameraChannel channel in Channels)
            {
                if (channel.Job != null) return true;
            }
            return false;
        }

        /// <summary>
        /// 현재 레시피 저장: 불러온 채널의 CAMn.vpp (Minimum, 이전 파일은 .bak) + recipe.xml (노출·이미지 경로 포함)
        /// </summary>
        public void SaveRecipe()
        {
            if (RecipeName == null) throw new InvalidOperationException("불러온 레시피가 없습니다.");
            SaveRecipeTo(RecipeName);
            WriteLog("RECIPE: '" + RecipeName + "' 저장");
        }

        private void SaveRecipeTo(string name)
        {
            Directory.CreateDirectory(MultiRecipeManager.FolderOf(System.RecipePath, name));

            foreach (CameraChannel channel in Channels)
            {
                channel.Recipe.ImagePath = channel.Files.SourcePath ?? "";
                if (channel.Job == null) continue;

                // Minimum: 툴의 마지막 입력·출력 이미지와 결과는 빼고 저장 (학습 패턴은 남음)
                string file = MultiRecipeManager.JobFileOf(System.RecipePath, name, channel.Index);
                VppFile.Save(channel.Job.ToolBlock, file, true);
                channel.Job.FilePath = file;
            }
            MultiRecipeManager.SaveSettings(MultiRecipeManager.SettingsFileOf(System.RecipePath, name), Recipe);
        }

        /// <summary>
        /// 다른 이름으로 저장: 새 폴더에 저장하고 그 레시피를 현재 레시피로 바꾼다.
        /// 이름 확인(MultiRecipeManager.CheckName)은 부르는 쪽에서 먼저 한다. 저장에 실패하면 새 폴더를 지우고 원래 레시피로 둔다.
        /// </summary>
        public void SaveRecipeAs(string name)
        {
            if (RecipeName == null) throw new InvalidOperationException("불러온 레시피가 없습니다.");

            string oldName = RecipeName;
            try
            {
                SaveRecipeTo(name);
            }
            catch
            {
                // 원래 파일 경로로 되돌리고, 만들다 만 폴더를 정리한다
                foreach (CameraChannel channel in Channels)
                {
                    if (channel.Job != null) channel.Job.FilePath = MultiRecipeManager.JobFileOf(System.RecipePath, oldName, channel.Index);
                }
                try { MultiRecipeManager.Delete(System.RecipePath, name); } catch { }
                throw;
            }

            RecipeName = name;
            System.LastRecipe = name;
            SaveSystemQuietly();

            WriteLog("RECIPE: '" + oldName + "' → '" + name + "' 다른 이름으로 저장");
            if (RecipeChanged != null) RecipeChanged();
        }

        /// <summary>
        /// 레시피에 기억된 이미지 파일/폴더를 다시 고른다. 없거나 없어졌으면 지금 골라 둔 것을 그대로 둔다.
        /// </summary>
        private static void RestoreImageSource(CameraChannel channel)
        {
            string path = channel.Recipe.ImagePath;
            if (string.IsNullOrEmpty(path)) return;

            if (Directory.Exists(path))
            {
                FileImageSource files = new FileImageSource();
                files.SetFolder(path);
                channel.Files = files;
            }
            else if (File.Exists(path))
            {
                FileImageSource files = new FileImageSource();
                files.SetSingleFile(path);
                channel.Files = files;
            }
        }

        #endregion

        #region 카메라

        /// <summary>
        /// 연결된 카메라 목록 (CONNECT CAMERA 탭 SEARCH).
        /// [안전] 카메라를 검색하는 것만으로 카메라 드라이버가 열리므로 종료 시 해제 대상으로 표시한다.
        /// </summary>
        public List<CameraInfo> FindCameras()
        {
            _cameraUsed = true;
            return CognexCameraSource.FindCameras();
        }

        /// <summary>
        /// 채널 연결 (indices: 채널 번호 1~4). 카메라 검색은 한 번만 한다. 확인 창은 부르는 쪽(화면)에서 띄운다.
        /// 작업 스레드에서 불러도 된다. 돌려주는 값: 실패한 채널의 오류 목록 (모두 성공하면 빈 목록)
        /// [안전] 같은 시리얼을 두 채널이 쓰면 뒤 채널은 연결하지 않는다.
        /// </summary>
        public List<string> ConnectChannels(IEnumerable<int> indices)
        {
            return ConnectChannels(indices, null);
        }

        /// <summary>
        /// 위와 같고, serials 에 채널 번호 → 시리얼이 있으면 저장된 시리얼 대신 그 카메라로 연결한다 (CONNECT CAMERA 탭에서 고른 카메라).
        /// system.xml 에는 SAVE CAMERA 때 저장한다. 저장된 것과 다른 카메라면 영상 형식은 그 카메라의 첫 번째 것.
        /// </summary>
        public List<string> ConnectChannels(IEnumerable<int> indices, IDictionary<int, string> serials)
        {
            List<string> errors = new List<string>();
            List<int> list = new List<int>(indices);

            // 실제 카메라 채널이 있을 때만 검색한다 (시험 카메라만 쓰면 카메라 드라이버를 건드리지 않음)
            bool needSearch = false;
            foreach (int index in list)
            {
                if (!Channel(index).IsFake) needSearch = true;
            }

            CogFrameGrabbers frameGrabbers = null;
            if (needSearch)
            {
                _cameraUsed = true;   // 검색하는 순간 드라이버가 열리므로 먼저 표시 (종료 시 해제)
                try
                {
                    frameGrabbers = new CogFrameGrabbers();
                }
                catch (Exception ex)
                {
                    errors.Add("카메라 검색 실패 - " + ex.Message);
                    WriteLog("CAMERA: 카메라 검색 실패 - " + ex.Message, LogKind.Ng);
                    return errors;
                }
            }

            List<string> usedSerials = new List<string>();
            foreach (CameraChannel channel in Channels)
            {
                if (channel.IsConnected && channel.Camera.Serial.Length > 0) usedSerials.Add(channel.Camera.Serial.ToUpperInvariant());
            }

            foreach (int index in list)
            {
                CameraChannel channel = Channel(index);
                ChannelSettings openWith = OpenSettings(channel, serials);
                string serial = (openWith.Serial ?? "").Trim().ToUpperInvariant();

                // 다시 연결하는 채널은 자기 시리얼을 목록에서 뺀다
                if (channel.IsConnected) usedSerials.Remove(channel.Camera.Serial.ToUpperInvariant());

                if (serial.Length > 0 && usedSerials.Contains(serial))
                {
                    string message = "같은 카메라를 다른 채널이 이미 쓰고 있어 연결하지 않음";
                    errors.Add(channel.Label + ": " + message);
                    WriteLog(index, "CAMERA: " + message, LogKind.Ng);
                    continue;
                }

                WriteLog(index, "CAMERA: 연결 중...");
                try
                {
                    channel.Connect(frameGrabbers, openWith);
                    usedSerials.Add(serial);
                    WriteLog(index, "CAMERA: 연결 - " + channel.Camera.CameraName + " / " + channel.Camera.VideoFormat + " / " + channel.Camera.AcquireMode);
                    ApplyExposure(channel);
                }
                catch (Exception ex)
                {
                    errors.Add(channel.Label + ": " + ex.Message);
                    WriteLog(index, "CAMERA: 연결 실패 - " + ex.Message, LogKind.Ng);
                }
                RaiseChannelChanged(index);
            }
            return errors;
        }

        /// <summary>
        /// 연결에 쓸 설정: 고른 시리얼이 저장된 것과 다르면 복사본에 시리얼을 바꿔 넣는다 (저장된 설정은 그대로).
        /// </summary>
        private static ChannelSettings OpenSettings(CameraChannel channel, IDictionary<int, string> serials)
        {
            string chosen;
            if (serials == null || !serials.TryGetValue(channel.Index, out chosen) || string.IsNullOrWhiteSpace(chosen)) return channel.Settings;
            if (string.Equals(chosen.Trim(), channel.Settings.Serial, StringComparison.OrdinalIgnoreCase)) return channel.Settings;

            ChannelSettings copy = new ChannelSettings();
            copy.Index = channel.Settings.Index;
            copy.Name = channel.Settings.Name;
            copy.Enabled = channel.Settings.Enabled;
            copy.Type = channel.Settings.Type;
            copy.Serial = chosen.Trim();
            copy.VideoFormat = "";   // 다른 카메라: 그 카메라의 첫 번째 영상 형식
            copy.TimeoutMs = channel.Settings.TimeoutMs;
            copy.PixelX = channel.Settings.PixelX;
            copy.PixelY = channel.Settings.PixelY;
            copy.PacketSize = channel.Settings.PacketSize;
            copy.Fake = channel.Settings.Fake;
            return copy;
        }

        /// <summary>
        /// 프로그램 시작 때: 저장된 카메라(사용 중이고 시리얼이 있는 채널)에 확인 창 없이 연결한다.
        /// 작업 스레드에서 불러도 된다. 돌려주는 값: 실패한 채널의 오류 목록
        /// </summary>
        public List<string> ConnectSavedCameras()
        {
            if (!System.AutoConnect)
            {
                WriteLog("CAMERA: 자동 연결 꺼짐 (system.xml AutoConnect)");
                return new List<string>();
            }

            List<int> indices = new List<int>();
            foreach (CameraChannel channel in Channels)
            {
                if (!channel.Settings.Enabled) continue;
                if (string.IsNullOrWhiteSpace(channel.Settings.Serial))
                {
                    WriteLog(channel.Index, "CAMERA: 저장된 카메라가 없어 자동 연결하지 않음 (CONNECT CAMERA 탭에서 연결 후 SAVE CAMERA)", LogKind.Warning);
                    continue;
                }
                indices.Add(channel.Index);
            }

            if (indices.Count == 0) return new List<string>();
            WriteLog("CAMERA: 저장된 카메라 " + indices.Count + " 대에 자동 연결");
            return ConnectChannels(indices);
        }

        public void DisconnectChannel(int index)
        {
            Channel(index).Disconnect();
            WriteLog(index, "CAMERA: 연결 닫음");
            RaiseChannelChanged(index);
        }

        /// <summary>
        /// 채널의 지금 카메라(시리얼, 영상 형식)를 system.xml 에 저장한다. 레시피를 불러왔으면 지금 노출도 recipe.xml 에 저장한다.
        /// 돌려주는 값: 레시피에 저장한 노출 (저장하지 않았으면 null)
        /// </summary>
        public double? SaveCameraSettings(int index)
        {
            CameraChannel channel = Channel(index);
            if (!channel.IsConnected) throw new InvalidOperationException(channel.Label + " 에 연결된 카메라가 없습니다. CONNECT 를 먼저 누르세요.");

            channel.Settings.Serial = channel.Camera.Serial;
            channel.Settings.VideoFormat = channel.Camera.VideoFormat;
            System.Save();
            WriteLog(index, "CAMERA: 설정 저장 - " + channel.Camera.CameraName + " / " + channel.Camera.VideoFormat);

            double? exposure = channel.Camera.Exposure;
            if (RecipeName == null || exposure == null) return null;

            channel.Recipe.ExposureMs = exposure.Value;
            MultiRecipeManager.SaveSettings(MultiRecipeManager.SettingsFileOf(System.RecipePath, RecipeName), Recipe);
            WriteLog(index, "CAMERA: 노출 " + exposure.Value + " ms 를 레시피 '" + RecipeName + "' 에 저장");
            return exposure;
        }

        /// <summary>
        /// 노출 변경: 카메라에 바로 적용하고 레시피 노출로 기억한다 (SAVE CAMERA 또는 레시피 SAVE 때 저장).
        /// </summary>
        public void SetExposure(int index, double exposureMs)
        {
            Channel(index).SetExposure(exposureMs);
        }

        private void ApplyExposure(CameraChannel channel)
        {
            LogKind kind;
            string message = channel.ApplyRecipeExposure(out kind);
            if (message != null) WriteLog(channel.Index, "CAMERA: " + message, kind);
        }

        #endregion

        #region 설정 / 종료

        /// <summary>SYSTEM 탭에서 바꾼 값을 저장한다.</summary>
        public void SaveSystem()
        {
            System.FillEmptyPaths();
            System.Save();
            if (SystemChanged != null) SystemChanged();
        }

        private void SaveSystemQuietly()
        {
            try
            {
                System.Save();
            }
            catch (Exception ex)
            {
                WriteLog("system.xml 저장 실패: " + ex.Message, LogKind.Warning);
            }
        }

        /// <summary>
        /// 프로그램 종료 시 정리: 레시피 → 채널 카메라 입력 → 카메라 연결 해제
        /// [안전] 중간 오류로 카메라 해제가 건너뛰어지지 않게 단계마다 오류를 무시한다.
        /// </summary>
        public void Shutdown()
        {
            // 편집 화면 연결을 먼저 끊는다
            try { if (RecipeUnloading != null) RecipeUnloading(); } catch { }

            // [안전] 응답 없는 채널(잠금을 못 잡음)은 기다리지 않고 건너뛴다 → 카메라 해제는 반드시 한다
            foreach (CameraChannel channel in Channels)
            {
                try
                {
                    if (!channel.TryShutdown(2000)) WriteLogQuietly("[" + channel.Label + "] 응답 없음 - 정리를 건너뛰고 카메라 해제로 넘어감", LogKind.Ng);
                }
                catch { }
            }
            RecipeName = null;
            ReleaseCameras();
        }

        /// <summary>
        /// 카메라(프레임 그래버) 연결 해제 - 프로그램 종료 시에만 호출한다. VProSTD VisionApp.ReleaseCameras 와 같다.
        /// [안전] 지우지 말 것: 카메라 연결을 끊지 않고 종료하면 R6025 오류창이 뜨고 멈춘다.
        /// 카메라를 쓴 경우에만 실행한다 (CogFrameGrabbers 를 만드는 것만으로 카메라를 검색하기 때문).
        /// </summary>
        private void ReleaseCameras()
        {
            if (!_cameraUsed)
            {
                WriteLogQuietly("CAMERA: 이번 실행에서 카메라를 쓰지 않아 해제할 것 없음", LogKind.Info);
                return;
            }

            int released = 0;
            List<string> errors = new List<string>();
            try
            {
                CogFrameGrabbers frameGrabbers = new CogFrameGrabbers();
                foreach (ICogFrameGrabber frameGrabber in frameGrabbers)
                {
                    try
                    {
                        frameGrabber.Disconnect(false);
                        released++;
                    }
                    catch (Exception ex)
                    {
                        // [안전] 한 대가 실패해도 나머지 카메라는 계속 해제한다
                        errors.Add(frameGrabber.Name + " - " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }
            _cameraUsed = false;

            if (errors.Count == 0) WriteLogQuietly("CAMERA: 해제 완료 (" + released + " 대)", LogKind.Info);
            else WriteLogQuietly("CAMERA: 해제 " + released + " 대, 실패 - " + string.Join(" / ", errors.ToArray()), LogKind.Ng);
        }

        private void WriteLogQuietly(string text, LogKind kind)
        {
            try { WriteLog(text, kind); } catch { }
        }

        #endregion
    }
}
