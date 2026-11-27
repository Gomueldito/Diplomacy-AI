using System.IO;
using System.Reflection;

namespace DiplomacyAI.Core
{
    internal static class Paths
    {
        // ...\Modules\DiplomacyAI\bin\Win64_Shipping_Client\DiplomacyAI.dll -> ...\Modules\DiplomacyAI
        public static readonly string ModuleDir =
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "..", ".."));

        public static string ConfigFile => Path.Combine(ModuleDir, "config.json");
        public static string LogDir => Path.Combine(ModuleDir, "logs");
    }
}
