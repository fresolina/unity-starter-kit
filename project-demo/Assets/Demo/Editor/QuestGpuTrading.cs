using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace Acurati.Demo.Editor
{
    /// <summary>
    /// Asks a Quest 3 to give the app one GPU level more for one CPU level less (Meta's CPU/GPU level trading). This is what
    /// lets it pick GPU level 5 without dynamic resolution. Written into the Android manifest of each build; other devices
    /// ignore it.
    /// </summary>
    public class QuestGpuTrading : IPostGenerateGradleAndroidProject
    {
        const string Name = "com.oculus.trade_cpu_for_gpu_amount";
        const string Android = "http://schemas.android.com/apk/res/android";

        public int callbackOrder => 100;

        public void OnPostGenerateGradleAndroidProject(string path) {
            string file = Path.Combine(path, "src/main/AndroidManifest.xml");
            var manifest = new XmlDocument();
            manifest.Load(file);
            var application = (XmlElement)manifest.SelectSingleNode("/manifest/application");
            XmlElement data = null;
            foreach (XmlNode node in application.ChildNodes) {
                if (node is XmlElement element && element.Name == "meta-data" && element.GetAttribute("name", Android) == Name) data = element;
            }
            if (data == null) {
                data = manifest.CreateElement("meta-data");
                application.AppendChild(data);
                data.SetAttribute("name", Android, Name);
            }
            data.SetAttribute("value", Android, "1");
            manifest.Save(file);
        }
    }
}
