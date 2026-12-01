using System.IO;
using System.Xml.Serialization;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// VProSTD(카메라 1대) 레시피 설정 (<레시피 이름>.recipe.xml). MultiCAM 에서는 IMPORT 때 노출·판정 툴 이름을 가져오는 데만 쓴다.
    /// </summary>
    public class RecipeSettings
    {
        public string ResultsAnalysisToolName = "";  // 결과 표에 쓸 CogResultsAnalysisTool 이름. 비우면 첫 번째
        public bool FileMode = false;                // 마지막 File Mode 상태
        public string LastImagePath = "";            // 마지막으로 고른 이미지 파일 또는 폴더
        public double ExposureMs = 0;                // 이 레시피의 카메라 노출 (ms). 0 이하면 카메라 값을 그대로 씀
    }

    /// <summary>
    /// VProSTD 레시피 파일 이름 규칙과 설정 읽기 (IMPORT 용).
    ///   <폴더>/<레시피 이름>.vpp, <폴더>/<레시피 이름>.recipe.xml
    /// MultiCAM 레시피(폴더 방식)는 MultiRecipeManager 에 있다.
    /// </summary>
    public static class RecipeManager
    {
        public const string Extension = ".vpp";
        public const string SettingsExtension = ".recipe.xml";

        public static string SettingsFileOf(string folder, string name)
        {
            return Path.Combine(folder, name + SettingsExtension);
        }

        public static RecipeSettings LoadSettings(string path)
        {
            if (!File.Exists(path)) return new RecipeSettings();

            XmlSerializer serializer = new XmlSerializer(typeof(RecipeSettings));
            using (FileStream stream = File.OpenRead(path))
            {
                return (RecipeSettings)serializer.Deserialize(stream);
            }
        }
    }
}
