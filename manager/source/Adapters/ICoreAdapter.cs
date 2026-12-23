using System.Collections.Generic;
using SVMetalManager.Models;

namespace SVMetalManager.Adapters
{
    public interface ICoreAdapter
    {
        CoreVersionRuntime Runtime { get; }
        VmProfile ReadProfile();
        void SaveProfile(VmProfile profile);
        void SetGlobalProxy(bool enabled);
        void SetAudioInput(bool enabled);
        void ResetToSafe720p();
        string GetLatestRunDir();
        List<string> ListRunDirs();
        string GetLatestGuardCsv();
    }
}
