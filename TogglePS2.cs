/* 
    @author: Brian Kittrell
    @description: C# Helper for toggling PowerShell 2.0 on and off by installing/uninstalling assemblies into the GAC and writing/deleting 
    registry keys. This is intended to be used in conjunction with the ps2DLC PowerShell module for managing PowerShell 2.0 on modern 
    Windows systems. Since Microsoft removed PowerShell 2.0 from Windows 10 and later, this helper provides a way to re-enable it if 
    needed for compatibility reasons. I needed it for SQL Server 2014 Express, which requires PowerShell 2.0 for its installation, but 
    I didn't want to leave PowerShell 2.0 enabled permanently on the systems.
    
    @basedOn: Original PowerShell code by Microsoft Corporation. All rights reserved.
*/
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.EnterpriseServices.Internal;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

internal static class TogglePS2
{
    private const string PowerShellOnePath = @"SOFTWARE\Microsoft\PowerShell\1";

    private static readonly SecurityIdentifier AdminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

    private static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: TogglePS2.exe enable|disable|install|uninstall|writeRegistry|deleteRegistry <ps2DLC folder>");
            return 10;
        }

        string mode = args[0].Trim().ToLowerInvariant();
        string dlcRoot = Path.GetFullPath(args[1]);

        if (!Directory.Exists(dlcRoot))
        {
            Console.Error.WriteLine("DLC folder was not found: " + dlcRoot);
            return 12;
        }

        try
        {
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            EnablePrivilege("SeBackupPrivilege");

            switch (mode)
            {
                case "enable":
                    InstallGac(dlcRoot);
                    WritePowerShellRegistry();
                    VerifyEnabled();
                    return 0;

                case "disable":
                    DeletePowerShellRegistry();
                    RemoveGac(dlcRoot);
                    VerifyDisabled();
                    return 0;

                case "install":
                    InstallGac(dlcRoot);
                    return 0;

                case "uninstall":
                    RemoveGac(dlcRoot);
                    return 0;

                case "writeregistry":
                    WritePowerShellRegistry();
                    VerifyEnabled();
                    return 0;

                case "deleteregistry":
                    DeletePowerShellRegistry();
                    VerifyDisabled();
                    return 0;

                default:
                    Console.Error.WriteLine("Mode must be enable, disable, install, uninstall, writeRegistry, or deleteRegistry.");
                    return 11;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 99;
        }
    }

    private static void InstallGac(string dlcRoot)
    {
        Console.WriteLine("Installing PowerShell 2.0 assemblies into the GAC...");
        RunGacOperation(dlcRoot, true);
    }

    private static void RemoveGac(string dlcRoot)
    {
        Console.WriteLine("Removing PowerShell 2.0 assemblies from the GAC...");
        RunGacOperation(dlcRoot, false);
    }

    private static void RunGacOperation(string dlcRoot, bool install)
    {
        List<string> assemblies = GetAssemblyPaths(dlcRoot).ToList();

        if (assemblies.Count == 0)
        {
            throw new InvalidOperationException("No assemblies were found under: " + dlcRoot);
        }

        Publish publish = new Publish();
        List<string> failures = new List<string>();

        foreach (string assemblyPath in assemblies)
        {
            try
            {
                if (install)
                {
                    Console.WriteLine("GAC install: " + assemblyPath);
                    publish.GacInstall(assemblyPath);
                }
                else
                {
                    Console.WriteLine("GAC remove:  " + assemblyPath);
                    publish.GacRemove(assemblyPath);
                }
            }
            catch (Exception ex)
            {
                string failure = assemblyPath + " :: " + ex.GetType().Name + " :: " + ex.Message;
                failures.Add(failure);
                Console.Error.WriteLine("ERROR: " + failure);
            }
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException("GAC operation failed for " + failures.Count + " assembly item(s).");
        }
    }

    private static IEnumerable<string> GetAssemblyPaths(string dlcRoot)
    {
        foreach (string arch in GetArchitectures(dlcRoot))
        {
            string binaryDir = Path.Combine(dlcRoot, "Binaries", arch);

            foreach (string assemblyPath in EnumerateDlls(binaryDir))
            {
                yield return assemblyPath;
            }

            foreach (string assemblyPath in GetResourceAssemblies(dlcRoot, arch))
            {
                yield return assemblyPath;
            }
        }
    }

    private static IEnumerable<string> GetArchitectures(string dlcRoot)
    {
        string amd64Dir = Path.Combine(dlcRoot, "Binaries", "amd64");
        string x86Dir = Path.Combine(dlcRoot, "Binaries", "x86");

        if (Environment.Is64BitOperatingSystem && Directory.Exists(amd64Dir))
        {
            yield return "amd64";
        }

        if (Directory.Exists(x86Dir))
        {
            yield return "x86";
        }
    }

    private static IEnumerable<string> GetResourceAssemblies(string dlcRoot, string arch)
    {
        string resourceRoot = Path.Combine(dlcRoot, "ResourceBinaries", arch);

        if (!Directory.Exists(resourceRoot))
        {
            yield break;
        }

        HashSet<string> cultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            CultureInfo.InstalledUICulture.Name,
            CultureInfo.CurrentUICulture.Name,
            "en-US"
        };

        foreach (string culture in cultures)
        {
            string cultureDir = Path.Combine(resourceRoot, culture);

            foreach (string assemblyPath in EnumerateDlls(cultureDir))
            {
                yield return assemblyPath;
            }
        }
    }

    private static IEnumerable<string> EnumerateDlls(string directory)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        foreach (string assemblyPath in Directory.GetFiles(directory, "*.dll").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            yield return assemblyPath;
        }
    }

    private static void WritePowerShellRegistry()
    {
        Console.WriteLine("Writing PowerShell 2.0 registry keys with registry ACL repair if needed...");

        RegistryView nativeView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
        WritePowerShellRegistryView(nativeView, GetNativePowerShellBase());

        if (Environment.Is64BitOperatingSystem)
        {
            string wowPowerShellBase = GetWowPowerShellBase();

            if (Directory.Exists(wowPowerShellBase))
            {
                WritePowerShellRegistryView(RegistryView.Registry32, wowPowerShellBase);
            }
            else
            {
                Console.WriteLine("32-bit WindowsPowerShell folder was not found; skipping 32-bit registry view.");
            }
        }
    }

    private static void WritePowerShellRegistryView(RegistryView view, string powerShellBase)
    {
        Console.WriteLine("Writing " + GetViewName(view) + " registry view...");

        SetRegistryValue(view, PowerShellOnePath, "Install", 1, RegistryValueKind.DWord);
        SetRegistryValue(view, PowerShellOnePath, "PID", "89383-100-0001260-04309", RegistryValueKind.String);

        string enginePath = PowerShellOnePath + @"\PowerShellEngine";
        SetRegistryValue(view, enginePath, "ApplicationBase", powerShellBase, RegistryValueKind.String);
        SetRegistryValue(view, enginePath, "ConsoleHostAssemblyName", "Microsoft.PowerShell.ConsoleHost, Version=1.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35, ProcessorArchitecture=msil", RegistryValueKind.String);
        SetRegistryValue(view, enginePath, "ConsoleHostModuleName", Path.Combine(powerShellBase, "Microsoft.PowerShell.ConsoleHost.dll"), RegistryValueKind.String);
        SetRegistryValue(view, enginePath, "PowerShellVersion", "2.0", RegistryValueKind.String);
        SetRegistryValue(view, enginePath, "PSCompatibleVersion", "1.0, 2.0", RegistryValueKind.String);
        SetRegistryValue(view, enginePath, "RuntimeVersion", "v2.0.50727", RegistryValueKind.String);

        string shellIdPath = PowerShellOnePath + @"\ShellIds\Microsoft.PowerShell";
        SetRegistryValue(view, shellIdPath, "Path", Path.Combine(powerShellBase, "powershell.exe"), RegistryValueKind.String);
        SetRegistryValue(view, shellIdPath, "ExecutionPolicy", "Bypass", RegistryValueKind.String);

        string diagnosticsPath = PowerShellOnePath + @"\ShellIds\ScriptedDiagnostics";
        SetRegistryValue(view, diagnosticsPath, "ExecutionPolicy", "Unrestricted", RegistryValueKind.String);
    }

    private static void SetRegistryValue(RegistryView view, string subPath, string valueName, object valueData, RegistryValueKind valueKind)
    {
        try
        {
            SetRegistryValueDirect(view, subPath, valueName, valueData, valueKind);
        }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine("Registry ACL repair: " + GetViewName(view) + @"\" + subPath);
            RepairRegistryAcl(view, subPath);
            SetRegistryValueDirect(view, subPath, valueName, valueData, valueKind);
        }
    }

    private static void SetRegistryValueDirect(RegistryView view, string subPath, string valueName, object valueData, RegistryValueKind valueKind)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
        using (RegistryKey key = baseKey.CreateSubKey(subPath, RegistryKeyPermissionCheck.ReadWriteSubTree))
        {
            if (key == null)
            {
                throw new InvalidOperationException("Could not open or create registry key: " + subPath);
            }

            key.SetValue(valueName, valueData, valueKind);
            Console.WriteLine("Registry set: HKLM\\" + subPath + "\\" + valueName);
        }
    }

    private static void DeletePowerShellRegistry()
    {
        Console.WriteLine("Removing PowerShell 2.0 registry keys...");

        RegistryView nativeView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
        DeletePowerShellRegistryView(nativeView);

        if (Environment.Is64BitOperatingSystem)
        {
            DeletePowerShellRegistryView(RegistryView.Registry32);
        }
    }

    private static void DeletePowerShellRegistryView(RegistryView view)
    {
        Console.WriteLine("Removing " + GetViewName(view) + " registry view...");

        try
        {
            DeleteRegistryTreeDirect(view, PowerShellOnePath);
        }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine("Registry ACL repair before delete: " + GetViewName(view) + @"\" + PowerShellOnePath);
            RepairKnownPowerShellTree(view);
            DeleteRegistryTreeDirect(view, PowerShellOnePath);
        }
    }

    private static void DeleteRegistryTreeDirect(RegistryView view, string subPath)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
        {
            try
            {
                baseKey.DeleteSubKeyTree(subPath, false);
                Console.WriteLine("Registry removed: HKLM\\" + subPath);
            }
            catch (ArgumentException)
            {
                Console.WriteLine("Registry absent: HKLM\\" + subPath);
            }
        }
    }

    private static void RepairKnownPowerShellTree(RegistryView view)
    {
        string[] paths =
        {
            PowerShellOnePath + @"\PowerShellEngine",
            PowerShellOnePath + @"\ShellIds\Microsoft.PowerShell",
            PowerShellOnePath + @"\ShellIds\ScriptedDiagnostics",
            PowerShellOnePath + @"\ShellIds",
            PowerShellOnePath
        };

        foreach (string path in paths)
        {
            if (RegistryKeyExists(view, path))
            {
                RepairRegistryAcl(view, path);
            }
        }
    }

    private static bool RegistryKeyExists(RegistryView view, string subPath)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
        using (RegistryKey key = baseKey.OpenSubKey(subPath, false))
        {
            return key != null;
        }
    }

    private static void RepairRegistryAcl(RegistryView view, string subPath)
    {
        List<string> repairPaths = GetPowerShellRepairPaths(subPath).ToList();

        foreach (string repairPath in repairPaths)
        {
            if (RegistryKeyExists(view, repairPath))
            {
                TryRepairRegistryAcl(view, repairPath);
            }
        }
    }

    private static IEnumerable<string> GetPowerShellRepairPaths(string subPath)
    {
        yield return PowerShellOnePath;

        if (!subPath.StartsWith(PowerShellOnePath + "\\", StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        string relativePath = subPath.Substring(PowerShellOnePath.Length + 1);
        string[] pathParts = relativePath.Split('\\');
        string currentPath = PowerShellOnePath;

        foreach (string pathPart in pathParts)
        {
            currentPath = currentPath + "\\" + pathPart;
            yield return currentPath;
        }
    }

    private static void TryRepairRegistryAcl(RegistryView view, string subPath)
    {
        try
        {
            SetRegistryOwner(view, subPath);
            GrantRegistryFullControl(view, subPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Registry ACL repair warning for HKLM\\" + subPath + ": " + ex.Message);
        }
    }

    private static void SetRegistryOwner(RegistryView view, string subPath)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
        using (RegistryKey key = baseKey.OpenSubKey(subPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
        {
            if (key == null)
            {
                return;
            }

            RegistrySecurity security = new RegistrySecurity();
            security.SetOwner(AdminsSid);
            key.SetAccessControl(security);
        }
    }

    private static void GrantRegistryFullControl(RegistryView view, string subPath)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
        using (RegistryKey key = baseKey.OpenSubKey(subPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadPermissions))
        {
            if (key == null)
            {
                return;
            }

            RegistrySecurity security = key.GetAccessControl(AccessControlSections.Access);
            security.AddAccessRule(new RegistryAccessRule(AdminsSid, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new RegistryAccessRule(SystemSid, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            key.SetAccessControl(security);
        }
    }

    private static void VerifyEnabled()
    {
        RegistryView nativeView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
        VerifyEnabledView(nativeView);

        if (Environment.Is64BitOperatingSystem && Directory.Exists(GetWowPowerShellBase()))
        {
            VerifyEnabledView(RegistryView.Registry32);
        }
    }

    private static void VerifyEnabledView(RegistryView view)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
        using (RegistryKey key = baseKey.OpenSubKey(PowerShellOnePath + @"\PowerShellEngine", false))
        {
            string version = key == null ? null : key.GetValue("PowerShellVersion") as string;

            if (!string.Equals(version, "2.0", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("PowerShell 2.0 registry verification failed for " + GetViewName(view) + " view.");
            }
        }

        Console.WriteLine("Verified PowerShell 2.0 registry view: " + GetViewName(view));
    }

    private static void VerifyDisabled()
    {
        RegistryView nativeView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
        VerifyDisabledView(nativeView);

        if (Environment.Is64BitOperatingSystem)
        {
            VerifyDisabledView(RegistryView.Registry32);
        }
    }

    private static void VerifyDisabledView(RegistryView view)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
        using (RegistryKey key = baseKey.OpenSubKey(PowerShellOnePath, false))
        {
            if (key != null)
            {
                throw new InvalidOperationException("PowerShell 2.0 registry verification failed. Key still exists in " + GetViewName(view) + " view.");
            }
        }

        Console.WriteLine("Verified PowerShell 2.0 registry removal: " + GetViewName(view));
    }

    private static string GetNativePowerShellBase()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0");
    }

    private static string GetWowPowerShellBase()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SysWOW64\WindowsPowerShell\v1.0");
    }

    private static string GetViewName(RegistryView view)
    {
        return view == RegistryView.Registry32 ? "32-bit" : "64-bit";
    }

    private static void EnablePrivilege(string privilegeName)
    {
        IntPtr tokenHandle;
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TokenAdjustPrivileges | TokenQuery, out tokenHandle))
        {
            return;
        }

        try
        {
            Luid luid;
            if (!LookupPrivilegeValue(null, privilegeName, out luid))
            {
                return;
            }

            TokenPrivileges tokenPrivileges = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };

            AdjustTokenPrivileges(tokenHandle, false, ref tokenPrivileges, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(tokenHandle);
        }
    }

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string systemName, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges, ref TokenPrivileges newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
