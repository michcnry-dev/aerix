using System.Reflection;
using Aerix.Core.Logging;

namespace Aerix.Core.Pro;

/// <summary>Finds and loads the AERIX Pro add-on, if it is installed.</summary>
public static class ProLoader
{
    public const string AssemblyFileName = "Aerix.Pro.dll";

    /// <summary>Folders searched, in order: the add-on folder in the data directory, then next to AERIX.exe.</summary>
    public static IEnumerable<string> SearchFolders(string appDirectory)
    {
        yield return AppPaths.ProDirectory;
        yield return appDirectory;
    }

    /// <summary>Path of the installed add-on, or null.</summary>
    public static string? FindAssembly(string appDirectory) => SearchFolders(appDirectory)
        .Select(d => Path.Combine(d, AssemblyFileName))
        .FirstOrDefault(File.Exists);

    /// <summary>
    /// Loads the add-on. Returns null when it isn't installed, was built for a different
    /// contract version, or fails to load (the reason is logged; the free app keeps working).
    /// </summary>
    public static IAerixProModule? TryLoad(string appDirectory)
    {
        var path = FindAssembly(appDirectory);
        if (path == null) return null;

        try
        {
            var assembly = Assembly.LoadFrom(path);
            var type = assembly.GetExportedTypes()
                .FirstOrDefault(t => typeof(IAerixProModule).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false });
            if (type == null)
            {
                Log.Warning($"{path} contains no AERIX Pro module.");
                return null;
            }

            var module = (IAerixProModule)Activator.CreateInstance(type)!;
            if (module.ContractVersion != ProContract.Version)
            {
                Log.Warning($"AERIX Pro add-on {module.Version} needs contract {module.ContractVersion}; this AERIX supports {ProContract.Version}. Update AERIX or the add-on.");
                return null;
            }

            Log.Info($"AERIX Pro add-on {module.Version} loaded from {path}.");
            return module;
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not load the AERIX Pro add-on from {path}.", ex);
            return null;
        }
    }
}
