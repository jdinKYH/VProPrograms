using Cognex.VisionPro;
using System;
using System.Threading;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 채널 하나 = 카메라 1대 + 검사 Job(ToolBlock) 1개 + 채널 설정 + 카운트.
    ///
    /// [안전] 카메라(fifo)·Job·노출에 손대는 일은 모두 이 클래스 메서드를 거치고, 메서드 안에서 채널 잠금(_lock)을 건다.
    ///   → 같은 채널을 두 곳(RUN 작업 스레드, CONNECT CAMERA 탭 LIVE, RECIPE 탭 편집 화면)이 동시에 쓰지 않게.
    ///   다른 채널끼리는 잠금이 따로라서 동시에 돌 수 있다.
    /// 0단계 시험: 카메라는 어느 스레드에서 열고 써도 된다 (COM 객체 아님). 그래서 작업 스레드(Task)에서 불러도 된다.
    /// 검사 메서드는 예외를 밖으로 던지지 않는다 (작업 스레드 예외는 프로그램을 끝내므로). 오류는 결과의 IsError 로 돌려준다.
    /// </summary>
    public class CameraChannel : IDisposable
    {
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

        public int Index { get; private set; }                      // 1~4

        public ChannelSettings Settings { get; internal set; }      // system.xml 채널 설정 (장비)
        public ChannelRecipe Recipe { get; internal set; }          // 레시피 채널 설정 (제품)
        public ICameraSource Camera { get; private set; }           // 연결 전에는 null
        public JobRunner Job { get; private set; }                  // 레시피를 불러오지 않았거나 CAMn.vpp 가 없으면 null
        public FileImageSource Files { get; internal set; }         // File Mode 이미지

        // 카운트 (오류는 NG 로 센다)
        public int TotalCount { get; private set; }
        public int OkCount { get; private set; }
        public int NgCount { get; private set; }

        /// <summary>연속 ERROR 횟수 (OK/NG 가 나오면 0). AUTO RUN 정지 판단용</summary>
        public int ConsecutiveErrors { get; private set; }

        public CameraChannel(int index, ChannelSettings settings, ChannelRecipe recipe)
        {
            Index = index;
            Settings = settings;
            Recipe = recipe;
            Files = new FileImageSource();
        }

        /// <summary>파일·폴더 이름과 로그에 쓰는 이름 (CAM1~4, 바뀌지 않음)</summary>
        public string Label
        {
            get { return "CAM" + Index; }
        }

        /// <summary>화면에 보이는 이름 (system.xml Name)</summary>
        public string DisplayName
        {
            get { return string.IsNullOrWhiteSpace(Settings.Name) ? Label : Settings.Name; }
        }

        public bool IsConnected
        {
            get { return Camera != null && Camera.IsConnected; }
        }

        /// <summary>검사 대상인지: 장비에 있고(system Enabled) 이 제품에서 쓰는(recipe Use) 채널</summary>
        public bool IsInspected
        {
            get { return Settings.Enabled && Recipe.Use; }
        }

        /// <summary>지금 다른 작업이 이 채널을 쓰고 있는지 (화면 버튼 막기용, 참고 값)</summary>
        public bool IsBusy
        {
            get { return _lock.CurrentCount == 0; }
        }

        #region 잠금

        /// <summary>
        /// 채널 잠금을 직접 잡는다 (RECIPE 탭 편집 화면에서 실행할 때 등). 시간 안에 못 잡으면 false.
        /// 잡았으면 반드시 Exit() 를 부른다.
        /// </summary>
        public bool TryEnter(int timeoutMs)
        {
            return _lock.Wait(timeoutMs);
        }

        public void Exit()
        {
            _lock.Release();
        }

        private void WithLock(Action work)
        {
            _lock.Wait();
            try
            {
                work();
            }
            finally
            {
                _lock.Release();
            }
        }

        private T WithLock<T>(Func<T> work)
        {
            _lock.Wait();
            try
            {
                return work();
            }
            finally
            {
                _lock.Release();
            }
        }

        #endregion

        #region 카메라

        /// <summary>시험용 카메라 채널인지 (Type = Fake)</summary>
        public bool IsFake
        {
            get { return Settings.Type == CameraTypes.Fake; }
        }

        /// <summary>
        /// 카메라 열기 (이미 열려 있으면 닫고 다시). frameGrabbers 는 부르는 쪽에서 한 번만 검색한 것 (시험 카메라면 null 이어도 됨).
        /// 실패하면 예외를 던진다 (MultiVisionApp 이 모아서 알림).
        /// </summary>
        internal void Connect(CogFrameGrabbers frameGrabbers)
        {
            Connect(frameGrabbers, Settings);
        }

        /// <summary>
        /// openWith 설정으로 카메라를 연다 (CONNECT CAMERA 탭에서 고른, 아직 저장하지 않은 카메라). 저장은 SAVE CAMERA 때.
        /// </summary>
        internal void Connect(CogFrameGrabbers frameGrabbers, ChannelSettings openWith)
        {
            WithLock(() =>
            {
                CloseCamera();
                Camera = OpenCamera(frameGrabbers, openWith);
            });
        }

        /// <summary>
        /// 카메라 종류에 맞는 입력을 만든다. (Euresys CameraLink 는 나중에 여기에 추가)
        /// </summary>
        private ICameraSource OpenCamera(CogFrameGrabbers frameGrabbers, ChannelSettings settings)
        {
            string type = string.IsNullOrEmpty(settings.Type) ? CameraTypes.CognexGigE : settings.Type;
            if (type == CameraTypes.Fake) return new FakeCameraSource(Index, settings.Fake);
            if (type == CameraTypes.CognexGigE)
            {
                if (frameGrabbers == null) throw new InvalidOperationException("카메라 검색 결과가 없습니다.");
                return CognexCameraSource.Open(frameGrabbers, settings);
            }
            throw new NotSupportedException("지원하지 않는 카메라 종류입니다: " + type);
        }

        internal void Disconnect()
        {
            WithLock(CloseCamera);
        }

        private void CloseCamera()
        {
            if (Camera == null) return;
            Camera.Dispose();
            Camera = null;
        }

        /// <summary>
        /// 레시피 노출을 카메라에 적용한다. 돌려주는 값: 로그에 남길 내용 (할 일이 없으면 null). kind 는 로그 종류.
        /// </summary>
        internal string ApplyRecipeExposure(out LogKind kind)
        {
            kind = LogKind.Info;
            if (Camera == null || Recipe.ExposureMs <= 0) return null;

            LogKind resultKind = LogKind.Info;
            string message = WithLock(() =>
            {
                if (Camera.Exposure == null)
                {
                    resultKind = LogKind.Warning;
                    return "이 카메라는 노출을 바꿀 수 없습니다 (레시피 노출 " + Recipe.ExposureMs + " ms 무시).";
                }
                try
                {
                    Camera.Exposure = Recipe.ExposureMs;
                    Camera.Flush();
                    return "레시피 노출 적용 - " + Recipe.ExposureMs + " ms";
                }
                catch (Exception ex)
                {
                    resultKind = LogKind.Warning;
                    return "레시피 노출 적용 실패 - " + ex.Message;
                }
            });
            kind = resultKind;
            return message;
        }

        /// <summary>
        /// 노출 변경: 카메라에 바로 적용하고 레시피 노출로 기억한다 (SAVE CAMERA 또는 레시피 SAVE 때 저장).
        /// </summary>
        public void SetExposure(double exposureMs)
        {
            WithLock(() =>
            {
                if (Camera == null) return;
                Camera.Exposure = exposureMs;
                Camera.Flush();   // [안전] 바꾸기 전 설정으로 찍힌 이미지가 남지 않게
                Recipe.ExposureMs = exposureMs;
            });
        }

        /// <summary>TRIGGER / LIVE: 1장 취득 (검사는 하지 않음). 실패하면 예외.</summary>
        public ICogImage GrabOnly()
        {
            return WithLock(() =>
            {
                if (Camera == null) throw new InvalidOperationException(Label + " 카메라가 연결되어 있지 않습니다.");
                return Camera.Grab();
            });
        }

        /// <summary>동시 취득 1단계: 요청만 보내고 티켓을 돌려준다. 실패하면 예외.</summary>
        public int StartGrab()
        {
            return WithLock(() =>
            {
                if (Camera == null) throw new InvalidOperationException(Label + " 카메라가 연결되어 있지 않습니다.");
                return Camera.StartGrab();
            });
        }

        /// <summary>동시 취득 2단계: 티켓의 이미지를 받는다. 실패하면 (Flush 한 뒤) 예외.</summary>
        public ICogImage CompleteGrab(int ticket)
        {
            return WithLock(() =>
            {
                if (Camera == null) throw new InvalidOperationException(Label + " 카메라가 연결되어 있지 않습니다.");
                return Camera.CompleteGrab(ticket);
            });
        }

        /// <summary>File Mode: 다음 이미지 파일을 읽는다. 실패하면 예외.</summary>
        public ICogImage NextFileImage(out string source)
        {
            _lock.Wait();
            try
            {
                return Files.Next(out source);
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>남은 취득 요청을 지운다 (STOP 등)</summary>
        public void Flush()
        {
            WithLock(() =>
            {
                if (Camera != null) Camera.Flush();
            });
        }

        #endregion

        #region Job

        /// <summary>
        /// Job 바꾸기. 이전 Job 을 돌려준다 (부르는 쪽에서 편집 화면 연결을 끊은 뒤 Dispose).
        /// </summary>
        internal JobRunner SwapJob(JobRunner job)
        {
            return WithLock(() =>
            {
                JobRunner old = Job;
                Job = job;
                return old;
            });
        }

        /// <summary>
        /// 고른 이미지 / TRIGGER 이미지를 Job 입력에 넣는다 (검사는 하지 않음). RECIPE 탭 편집 화면에서 바로 실행해 볼 수 있게.
        /// Job 이 없거나 InputImage 입력이 없으면 아무것도 하지 않는다. 돌려주는 값: 실패 내용 (성공·할 일 없음이면 null)
        /// </summary>
        public string SetJobInputImage(ICogImage image)
        {
            if (image == null) return null;
            return WithLock(() =>
            {
                if (Job == null || !Job.ToolBlock.Inputs.Contains(JobRunner.InputImageName)) return null;
                try
                {
                    Job.SetInputImage(image, Settings.PixelX, Settings.PixelY);
                    return null;
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            });
        }

        #endregion

        #region 검사

        /// <summary>
        /// RUN ONCE: 이미지 얻기(File Mode: 파일 / 아니면: 카메라) → 검사 → 카운트. 예외를 던지지 않는다.
        /// </summary>
        public InspectionResult AcquireAndInspect(bool fileMode)
        {
            _lock.Wait();
            try
            {
                ICogImage image;
                string source;
                try
                {
                    if (fileMode)
                    {
                        image = Files.Next(out source);
                    }
                    else
                    {
                        if (Camera == null) throw new InvalidOperationException("카메라가 연결되어 있지 않습니다. CONNECT CAMERA 탭에서 연결하거나 File Mode 를 켜세요.");
                        source = "CAMERA";
                        image = Camera.Grab();
                    }
                }
                catch (Exception ex)
                {
                    return CountAndReturn(ErrorResult(fileMode ? "FILE" : "CAMERA", ex.Message, null));
                }
                return InspectCore(image, source);
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// 이미 얻은 이미지로 검사 → 카운트 (AUTO RUN: 동시 취득 뒤). 예외를 던지지 않는다.
        /// </summary>
        public InspectionResult Inspect(ICogImage image, string source)
        {
            _lock.Wait();
            try
            {
                return InspectCore(image, source);
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// 이미지를 얻지 못한 회차: ERROR 결과를 만들고 카운트한다 (AUTO RUN: 동시 취득 실패).
        /// </summary>
        public InspectionResult CountImageError(string source, string message)
        {
            return WithLock(() => CountAndReturn(ErrorResult(source, message, null)));
        }

        private InspectionResult InspectCore(ICogImage image, string source)
        {
            InspectionResult result;
            if (Job == null)
            {
                result = ErrorResult(source, "레시피에 " + Label + " Job 이 없습니다.", image);
            }
            else
            {
                try
                {
                    result = Job.Run(image, Settings.PixelX, Settings.PixelY, Recipe.ResultsAnalysisToolName, Recipe.DisplayRecordName);
                    result.Source = source;
                }
                catch (Exception ex)
                {
                    // [안전] ToolBlock 실행 중 예외도 이 채널의 ERROR 로만 처리한다
                    result = ErrorResult(source, "검사 중 오류: " + ex.Message, image);
                }
            }
            return CountAndReturn(result);
        }

        private static InspectionResult ErrorResult(string source, string message, ICogImage image)
        {
            InspectionResult result = new InspectionResult();
            result.IsError = true;
            result.Message = message;
            result.Source = source;
            result.Image = image;
            return result;
        }

        /// <summary>카운트 (오류는 NG). 잠금 안에서 부른다.</summary>
        private InspectionResult CountAndReturn(InspectionResult result)
        {
            TotalCount++;
            if (result.Ok) OkCount++;
            else NgCount++;

            if (result.IsError) ConsecutiveErrors++;
            else ConsecutiveErrors = 0;
            return result;
        }

        public void ResetCounts()
        {
            WithLock(() =>
            {
                TotalCount = 0;
                OkCount = 0;
                NgCount = 0;
                ConsecutiveErrors = 0;
            });
        }

        /// <summary>AUTO RUN 을 시작할 때 연속 오류 수만 지운다</summary>
        public void ResetConsecutiveErrors()
        {
            WithLock(() => ConsecutiveErrors = 0);
        }

        #endregion

        /// <summary>
        /// 종료 정리: timeoutMs 안에 채널 잠금을 잡으면 Job·카메라 입력을 정리하고 true.
        /// 못 잡으면(채널이 응답 없음) 건드리지 않고 false → 부르는 쪽은 기다리지 않고 카메라 해제로 넘어간다.
        /// </summary>
        internal bool TryShutdown(int timeoutMs)
        {
            if (!_lock.Wait(timeoutMs)) return false;
            try
            {
                if (Job != null) Job.Dispose();
                Job = null;
                CloseCamera();
                return true;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// 정리: Job 과 카메라 입력. 카메라 자체 해제(ReleaseCameras)는 MultiVisionApp 이 종료 때 한다.
        /// [안전] 편집 화면 연결을 먼저 끊은 뒤에 부를 것.
        /// </summary>
        public void Dispose()
        {
            WithLock(() =>
            {
                if (Job != null) Job.Dispose();
                Job = null;
                CloseCamera();
            });
        }
    }
}
