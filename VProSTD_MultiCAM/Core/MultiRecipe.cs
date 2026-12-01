using Cognex.VisionPro;
using Cognex.VisionPro.ToolBlock;
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 레시피의 채널 하나 설정 (recipe.xml 안에 4개)
    /// </summary>
    public class ChannelRecipe
    {
        public int Index;                              // 1~4 (EnsureChannels 가 정함)
        public bool Use = true;                        // 이 제품에서 이 채널을 검사하는지 (system.xml Enabled 와 둘 다 켜져야 검사)
        public double ExposureMs = 0;                  // 이 레시피의 카메라 노출 (ms). 0 이하면 카메라 값을 그대로 씀
        public string ResultsAnalysisToolName = "";    // 판정할 CogResultsAnalysisTool 이름. 비우면 처음 찾은 것
        public string DisplayRecordName = "";          // 화면에 보여 줄 Record. 비우면 JobRunner.DisplayRecordName
        public string ImagePath = "";                  // File Mode 이미지 파일 또는 폴더
    }

    /// <summary>
    /// 레시피 하나의 설정 (<레시피 폴더>/recipe.xml)
    /// </summary>
    public class MultiRecipeSettings
    {
        public int Version = 1;                        // 설정 파일 형식 번호 (항목이 바뀌면 올림)
        public bool FileMode = false;                  // 4채널 모두 이미지 파일로 검사 (채널마다 섞지 않음)

        // [주의] 여기서 미리 채우지 말 것: XmlSerializer 가 파일 내용을 뒤에 덧붙인다. EnsureChannels 로 채운다.
        public List<ChannelRecipe> Channels = new List<ChannelRecipe>();

        public void EnsureChannels()
        {
            if (Channels == null) Channels = new List<ChannelRecipe>();
            while (Channels.Count > SystemSettings.ChannelCount) Channels.RemoveAt(Channels.Count - 1);
            while (Channels.Count < SystemSettings.ChannelCount) Channels.Add(new ChannelRecipe());

            for (int i = 0; i < SystemSettings.ChannelCount; i++)
            {
                if (Channels[i] == null) Channels[i] = new ChannelRecipe();
                Channels[i].Index = i + 1;
            }
        }

        /// <summary>채널 번호(1~4)의 설정</summary>
        public ChannelRecipe Channel(int index)
        {
            return Channels[index - 1];
        }
    }

    /// <summary>
    /// 레시피 파일 관리. 레시피 = Recipe Path 안의 폴더 하나 (폴더 이름 = 레시피 이름)
    ///   <RecipePath>/<이름>/CAM1.vpp ~ CAM4.vpp   채널별 검사 ToolBlock (VProSTD Job 작성 규칙과 같음)
    ///   <RecipePath>/<이름>/recipe.xml            MultiRecipeSettings (없으면 기본값)
    /// 카메라(이미지 취득) 설정은 레시피에 넣지 않는다 → system.xml 의 Channels
    /// </summary>
    public static class MultiRecipeManager
    {
        public const string SettingsFileName = "recipe.xml";

        public static string FolderOf(string recipePath, string name)
        {
            return Path.Combine(recipePath, name);
        }

        /// <summary>채널 Job 파일: <레시피 폴더>/CAMn.vpp</summary>
        public static string JobFileOf(string recipePath, string name, int index)
        {
            return Path.Combine(FolderOf(recipePath, name), "CAM" + index + RecipeManager.Extension);
        }

        public static string SettingsFileOf(string recipePath, string name)
        {
            return Path.Combine(FolderOf(recipePath, name), SettingsFileName);
        }

        /// <summary>
        /// 레시피 이름 목록: Recipe Path 안의 폴더 중 recipe.xml 또는 CAMn.vpp 가 있는 것
        /// </summary>
        public static List<string> GetNames(string recipePath)
        {
            List<string> names = new List<string>();
            if (!Directory.Exists(recipePath)) return names;

            foreach (string folder in Directory.GetDirectories(recipePath))
            {
                string name = Path.GetFileName(folder);
                if (File.Exists(SettingsFileOf(recipePath, name)) || HasAnyJob(recipePath, name)) names.Add(name);
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        private static bool HasAnyJob(string recipePath, string name)
        {
            for (int i = 1; i <= SystemSettings.ChannelCount; i++)
            {
                if (File.Exists(JobFileOf(recipePath, name, i))) return true;
            }
            return false;
        }

        /// <summary>
        /// 사용자가 입력한 이름에서 앞뒤 공백을 뗀다.
        /// </summary>
        public static string CleanName(string name)
        {
            return (name ?? "").Trim();
        }

        /// <summary>
        /// 새 이름 확인. 문제가 있으면 오류 메시지, 문제없으면 null
        /// </summary>
        public static string CheckName(string recipePath, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "이름을 입력하세요.";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "이름에 쓸 수 없는 글자가 있습니다.";
            if (name == "." || name == "..") return "쓸 수 없는 이름입니다.";
            if (Directory.Exists(FolderOf(recipePath, name)) || File.Exists(FolderOf(recipePath, name))) return "같은 이름의 레시피(폴더)가 이미 있습니다.";
            return null;
        }

        /// <summary>
        /// 새 레시피: 폴더를 만들고, 채널마다 빈 ToolBlock(InputImage 입력, Result 출력)과 recipe.xml 을 저장한다.
        /// </summary>
        public static void Create(string recipePath, string name)
        {
            Directory.CreateDirectory(FolderOf(recipePath, name));

            for (int i = 1; i <= SystemSettings.ChannelCount; i++)
            {
                CogToolBlock toolBlock = new CogToolBlock();
                toolBlock.Name = "CAM" + i;
                toolBlock.Inputs.Add(new CogToolBlockTerminal(JobRunner.InputImageName, typeof(ICogImage)));
                toolBlock.Outputs.Add(new CogToolBlockTerminal(JobRunner.ResultName, false));

                VppFile.Save(toolBlock, JobFileOf(recipePath, name, i), false);
                VppFile.Release(toolBlock);
            }

            SaveSettings(SettingsFileOf(recipePath, name), NewSettings());
        }

        /// <summary>
        /// 레시피 복사: CAMn.vpp 와 recipe.xml 만 새 폴더로 복사한다 (.bak 등 다른 파일은 복사하지 않음).
        /// </summary>
        public static void Copy(string recipePath, string sourceName, string newName)
        {
            Directory.CreateDirectory(FolderOf(recipePath, newName));

            for (int i = 1; i <= SystemSettings.ChannelCount; i++)
            {
                string source = JobFileOf(recipePath, sourceName, i);
                if (File.Exists(source)) File.Copy(source, JobFileOf(recipePath, newName, i));
            }

            string settings = SettingsFileOf(recipePath, sourceName);
            if (File.Exists(settings)) File.Copy(settings, SettingsFileOf(recipePath, newName));
        }

        /// <summary>
        /// 레시피 삭제: CAMn.vpp, CAMn.vpp.bak, recipe.xml 만 지운다.
        /// 폴더에 다른 파일이 남아 있으면 폴더는 지우지 않는다 (사용자 파일 보호).
        /// 돌려주는 값: 폴더까지 지웠으면 true
        /// </summary>
        public static bool Delete(string recipePath, string name)
        {
            for (int i = 1; i <= SystemSettings.ChannelCount; i++)
            {
                string file = JobFileOf(recipePath, name, i);
                DeleteIfExists(file);
                DeleteIfExists(file + ".bak");
            }
            DeleteIfExists(SettingsFileOf(recipePath, name));

            string folder = FolderOf(recipePath, name);
            if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0)
            {
                Directory.Delete(folder);
                return true;
            }
            return false;
        }

        private static void DeleteIfExists(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }

        /// <summary>
        /// 가져오기: VProSTD 레시피(.vpp, 옆에 .recipe.xml 이 있으면 노출·판정 툴 이름도)를 이 레시피의 채널 index 로 복사한다.
        /// [안전] 바이트로만 확인해서 ToolBlock 이 아니면 거부한다 (VisionPro 로 열지 않음).
        /// 이미 CAMn.vpp 가 있으면 .bak 으로 남기고 덮어쓴다. recipe.xml 은 저장한다.
        /// 돌려주는 값: 알릴 내용 목록 (경고). 거부하면 예외.
        /// </summary>
        public static List<string> Import(string recipePath, string name, int index, string sourceVppPath)
        {
            List<string> notes = new List<string>();

            VppFileInfo info = VppInspector.Inspect(sourceVppPath);
            if (info.Kind != VppKind.ToolBlock && info.Kind != VppKind.Unknown)
            {
                throw new InvalidOperationException(Path.GetFileName(sourceVppPath) + " 은(는) ToolBlock 파일이 아닙니다: " + info.RootTypeName);
            }
            if (info.HasAcqFifo || info.HasIOSettings)
            {
                notes.Add(Path.GetFileName(sourceVppPath) + " 에 카메라(AcqFifo) 또는 I/O 설정이 들어 있습니다. QuickBuild 에서 지우고 다시 저장하세요.");
            }

            Directory.CreateDirectory(FolderOf(recipePath, name));
            string target = JobFileOf(recipePath, name, index);
            if (File.Exists(target)) File.Copy(target, target + ".bak", true);
            File.Copy(sourceVppPath, target, true);

            // VProSTD 레시피 설정(<이름>.recipe.xml)이 있으면 노출과 판정 툴 이름을 가져온다
            string settingsPath = SettingsFileOf(recipePath, name);
            MultiRecipeSettings settings = LoadSettings(settingsPath);
            ChannelRecipe channel = settings.Channel(index);

            string folder = Path.GetDirectoryName(sourceVppPath);
            string oldName = Path.GetFileNameWithoutExtension(sourceVppPath);
            string oldSettingsPath = RecipeManager.SettingsFileOf(folder, oldName);
            if (File.Exists(oldSettingsPath))
            {
                RecipeSettings old = RecipeManager.LoadSettings(oldSettingsPath);
                channel.ExposureMs = old.ExposureMs;
                channel.ResultsAnalysisToolName = old.ResultsAnalysisToolName ?? "";
                notes.Add("노출 " + old.ExposureMs + " ms, 판정 툴 '" + channel.ResultsAnalysisToolName + "' 을(를) 가져왔습니다.");
            }
            channel.Use = true;
            SaveSettings(settingsPath, settings);
            return notes;
        }

        public static MultiRecipeSettings NewSettings()
        {
            MultiRecipeSettings settings = new MultiRecipeSettings();
            settings.EnsureChannels();
            return settings;
        }

        public static MultiRecipeSettings LoadSettings(string path)
        {
            if (!File.Exists(path)) return NewSettings();

            XmlSerializer serializer = new XmlSerializer(typeof(MultiRecipeSettings));
            MultiRecipeSettings settings;
            using (FileStream stream = File.OpenRead(path))
            {
                settings = (MultiRecipeSettings)serializer.Deserialize(stream);
            }
            if (settings == null) settings = new MultiRecipeSettings();
            settings.EnsureChannels();
            return settings;
        }

        public static void SaveSettings(string path, MultiRecipeSettings settings)
        {
            XmlSerializer serializer = new XmlSerializer(typeof(MultiRecipeSettings));
            using (FileStream stream = File.Create(path))
            {
                serializer.Serialize(stream, settings);
            }
        }
    }
}
