using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using System.Xml.Serialization;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 프로그램 공통 설정 (SYSTEM 탭).
    /// 파일 위치는 실행 파일 옆 system.xml 로 고정한다.
    /// (System Path 안에 두면, 경로를 읽기 전에 그 경로를 알아야 하는 문제가 생김)
    /// </summary>
    public class SystemSettings
    {
        public double PixelX = 1.0;          // mm/pixel (ToolBlock 에 PixelX 입력이 있으면 넣어 줌)
        public double PixelY = 1.0;

        public string BasePath = "";
        public string SystemPath = "";
        public string RecipePath = "";
        public string LogPath = "";
        public string ResultPath = "";

        public bool SaveAsJpg = false;       // false = BMP, true = JPG
        public bool OriginSave = true;       // 원본 이미지 저장
        public bool ResultSave = true;       // 검사 그래픽이 그려진 화면 저장

        public string LastRecipe = "";       // 마지막으로 불러온 레시피 (다음 실행 때 자동으로 불러옴)

        // 엔지니어 모드 비밀번호 (비밀번호 자체가 아니라 계산한 값만 저장, Core/EngineerPassword.cs).
        // 둘 다 비우면 다음에 엔지니어 탭을 누를 때 새 비밀번호를 정한다 (비밀번호를 잊었을 때)
        public string EngineerPasswordSalt = "";
        public string EngineerPasswordHash = "";

        public CameraSettings Camera = new CameraSettings();   // [1단계 화면용, 5단계에서 지움] 카메라 1대 설정

        // ----- 4카메라 (MultiCAM) -----
        public int Version = 1;                        // 설정 파일 형식 번호 (항목이 바뀌면 올림)
        public bool AutoConnect = true;                // 프로그램 시작 때 저장된 카메라(채널별 Serial)에 자동 연결
        public int MaxConsecutiveErrors = 3;           // 한 채널이 연속 이만큼 ERROR 이면 AUTO RUN 정지
        public int ChannelResponseTimeoutMs = 10000;   // 한 회차(취득+검사)가 이보다 오래 걸리면 "응답 없음" → AUTO 정지
        public bool ParallelInspect = true;            // AUTO 회차에서 4채널 검사를 동시에 (false = 차례로). 장비에서 재 보고 정함
        public string TriggerMode = TriggerModes.Software;   // 지금은 Software 만. 나중에 Hardware (PLC 신호 1개로 4대)

        // 채널 CAM1~CAM4 (ChannelCount 개). 비어 있거나 모자라면 LoadFrom 에서 채운다.
        // [주의] 여기서 미리 채우지 말 것: XmlSerializer 가 파일 내용을 뒤에 덧붙여 8개가 된다.
        public List<ChannelSettings> Channels = new List<ChannelSettings>();

        public const int ChannelCount = 4;

        /// <summary>
        /// 이 설정을 저장할 파일. 비어 있으면 실행 파일 옆 system.xml (시험할 때만 다른 파일을 씀, LoadAt)
        /// </summary>
        [XmlIgnore]
        public string HomeFile;

        /// <summary>
        /// 설정 파일 위치: 실행 파일 옆 system.xml
        /// </summary>
        public static string FilePath
        {
            get { return Path.Combine(Application.StartupPath, "system.xml"); }
        }

        /// <summary>
        /// 실행 파일 옆 system.xml 을 읽는다. 파일이 없으면 기본값(실행 파일 옆 Data 폴더)을 만든다.
        /// </summary>
        public static SystemSettings Load()
        {
            return LoadFrom(FilePath);
        }

        /// <summary>
        /// 지정한 설정 파일을 읽는다 (SYSTEM 탭 LOAD). 파일이 없으면 기본값.
        /// </summary>
        public static SystemSettings LoadFrom(string path)
        {
            SystemSettings settings = null;

            if (File.Exists(path))
            {
                XmlSerializer serializer = new XmlSerializer(typeof(SystemSettings));
                using (FileStream stream = File.OpenRead(path))
                {
                    settings = (SystemSettings)serializer.Deserialize(stream);
                }
            }

            if (settings == null) settings = new SystemSettings();
            if (settings.Camera == null) settings.Camera = new CameraSettings();
            settings.EnsureChannels();
            settings.FillEmptyPaths();
            return settings;
        }

        /// <summary>
        /// 지정한 파일을 읽고, 저장(Save)도 그 파일에 한다. 시험용 (실제 프로그램은 Load).
        /// </summary>
        public static SystemSettings LoadAt(string path)
        {
            SystemSettings settings = LoadFrom(path);
            settings.HomeFile = path;
            return settings;
        }

        /// <summary>
        /// 채널을 정확히 ChannelCount 개로 맞추고, 번호(1~4)와 빈 이름을 채운다.
        /// </summary>
        public void EnsureChannels()
        {
            if (Channels == null) Channels = new List<ChannelSettings>();
            while (Channels.Count > ChannelCount) Channels.RemoveAt(Channels.Count - 1);
            while (Channels.Count < ChannelCount) Channels.Add(new ChannelSettings());

            for (int i = 0; i < ChannelCount; i++)
            {
                if (Channels[i] == null) Channels[i] = new ChannelSettings();
                Channels[i].Index = i + 1;
                if (string.IsNullOrWhiteSpace(Channels[i].Name)) Channels[i].Name = "CAM" + (i + 1);
            }
        }

        /// <summary>
        /// 실행 파일 옆 system.xml 에 저장 (다음 실행 때 이 값을 씀)
        /// </summary>
        public void Save()
        {
            SaveTo(string.IsNullOrEmpty(HomeFile) ? FilePath : HomeFile);
        }

        /// <summary>
        /// 지정한 파일에 저장 (SYSTEM 탭 SAVE 에서 고른 파일)
        /// </summary>
        public void SaveTo(string path)
        {
            XmlSerializer serializer = new XmlSerializer(typeof(SystemSettings));
            using (FileStream stream = File.Create(path))
            {
                serializer.Serialize(stream, this);
            }
        }

        /// <summary>
        /// 비어 있는 경로를 기본값으로 채우고, 폴더가 없으면 만든다.
        /// </summary>
        public void FillEmptyPaths()
        {
            if (string.IsNullOrWhiteSpace(BasePath)) BasePath = Path.Combine(Application.StartupPath, "Data");
            if (string.IsNullOrWhiteSpace(SystemPath)) SystemPath = Path.Combine(BasePath, "System");
            if (string.IsNullOrWhiteSpace(RecipePath)) RecipePath = Path.Combine(BasePath, "Recipe");
            if (string.IsNullOrWhiteSpace(LogPath)) LogPath = Path.Combine(BasePath, "Log");
            if (string.IsNullOrWhiteSpace(ResultPath)) ResultPath = Path.Combine(BasePath, "Result");

            CreateFolder(SystemPath);
            CreateFolder(RecipePath);
            CreateFolder(LogPath);
            CreateFolder(ResultPath);
        }

        private static void CreateFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
            }
            catch (Exception)
            {
                // 만들 수 없는 경로(없는 드라이브 등)는 사용할 때 오류로 알린다
            }
        }
    }

    /// <summary>
    /// 카메라 연결 설정 (레시피와 무관, 장비마다 하나).
    /// .vpp(CogAcqFifoTool) 를 쓰지 않고 이 값으로 코드에서 직접 카메라를 연다.
    /// 노출은 제품마다 다르므로 여기 두지 않고 레시피 설정(RecipeSettings.ExposureMs)에 둔다.
    /// </summary>
    public class CameraSettings
    {
        public string Type = CameraTypes.CognexGigE;   // 카메라 종류 (나중에 Euresys CameraLink 추가)
        public string Serial = "";                     // 카메라 시리얼. 비우면 첫 번째 카메라
        public string VideoFormat = "";                // 비우면 카메라의 첫 번째 영상 형식
        public int TimeoutMs = 2000;                   // 1장 취득 제한 시간
        public bool AutoConnect = true;                // 프로그램 시작 때 저장된 카메라(Serial)에 자동 연결. 끄려면 system.xml 에서 false
    }

    /// <summary>
    /// 채널(카메라) 하나의 설정 (장비 설정, 레시피와 무관). system.xml 의 Channels 안에 4개.
    /// 노출은 제품마다 다르므로 여기 두지 않고 레시피 채널 설정(ChannelRecipe.ExposureMs)에 둔다.
    /// </summary>
    public class ChannelSettings
    {
        public int Index;                              // 1~4 (EnsureChannels 가 정함)
        public string Name = "";                       // 화면에 보이는 이름 (예: "상부 좌"). 파일·폴더 이름에는 쓰지 않고 CAM1~4 를 쓴다
        public bool Enabled = true;                    // 장비에 이 카메라가 있는지. false 면 연결·검사에서 뺀다
        public string Type = CameraTypes.CognexGigE;
        public string Serial = "";                     // 카메라 시리얼. 비어 있으면 연결하지 않는다 (첫 번째 카메라로 대신하지 않음)
        public string VideoFormat = "";                // 비우면 카메라의 첫 번째 영상 형식
        public int TimeoutMs = 2000;                   // 1장 취득 제한 시간
        public double PixelX = 1.0;                    // mm/pixel (ToolBlock 에 PixelX 입력이 있으면 넣어 줌)
        public double PixelY = 1.0;
        public int PacketSize = 0;                     // GigE 패킷 크기. 0 이면 카메라가 정한 값

        // Type = "Fake" 일 때만 쓰는 시험용 설정 (카메라 없이 동시 실행·오류 시험). 비어 있으면 system.xml 에 나오지 않는다.
        public FakeCameraOptions Fake;
    }

    /// <summary>
    /// 시험용 카메라(FakeCameraSource) 설정. 실제 장비에서는 쓰지 않는다.
    /// </summary>
    public class FakeCameraOptions
    {
        public string ImagePath = "";     // 이미지 파일 또는 폴더 (차례로 돌려줌)
        public int DelayMs = 100;         // 1장 취득 시간 흉내
        public int FailEvery = 0;         // n 번째마다 취득 실패 (0 = 실패 없음)
        public int FailFrom = 0;          // n 번째부터 계속 실패 (케이블 빠짐 흉내, 0 = 없음)
        public int HangFrom = 0;          // n 번째 취득에서 멈춤 (응답 없음 흉내, 0 = 없음)
    }

    public static class CameraTypes
    {
        public const string CognexGigE = "CognexGigE";
        public const string Fake = "Fake";             // 시험용 (FakeCameraSource)
    }
}
