using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LiquidDockSetup;

internal static class Program
{
    private const string AppName = "LiquidDock";
    private const string AppVersion = "1.0.0";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LiquidDock";

    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (Array.Exists(args, a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            RunUninstall();
            return;
        }

        Application.Run(new SetupForm());
    }

    internal static string GetInstallDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

    internal static string GetStartMenuShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), $"{AppName}.lnk");

    internal static string GetDesktopShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{AppName}.lnk");

    internal static void StopRunningApp()
    {
        foreach (var p in Process.GetProcessesByName(AppName))
        {
            try { p.Kill(); p.WaitForExit(1500); } catch { }
            finally { p.Dispose(); }
        }
    }

    internal static void InstallApp(bool createDesktopShortcut, bool startWithWindows)
    {
        StopRunningApp();

        string installDir = GetInstallDir();
        Directory.CreateDirectory(installDir);

        string exeTarget = Path.Combine(installDir, "LiquidDock.exe");
        string icoTarget = Path.Combine(installDir, "app.ico");
        string uninstTarget = Path.Combine(installDir, "Uninstall.exe");

        ExtractResource("LiquidDockSetup.LiquidDock.exe", exeTarget);
        ExtractResource("LiquidDockSetup.app.ico", icoTarget);

        string? selfExe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(selfExe) && File.Exists(selfExe) &&
            !string.Equals(Path.GetFullPath(selfExe), Path.GetFullPath(uninstTarget), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(selfExe, uninstTarget, overwrite: true);
        }

        CreateShortcut(GetStartMenuShortcutPath(), exeTarget, icoTarget, "LiquidDock — macOS-style Dock & Media Notch");
        if (createDesktopShortcut)
        {
            CreateShortcut(GetDesktopShortcutPath(), exeTarget, icoTarget, "LiquidDock — macOS-style Dock & Media Notch");
        }

        using (var runKey = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
        {
            if (startWithWindows) runKey?.SetValue(AppName, $"\"{exeTarget}\"");
            else runKey?.DeleteValue(AppName, throwOnMissingValue: false);
        }

        using (var uKey = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            uKey.SetValue("DisplayName", AppName);
            uKey.SetValue("DisplayVersion", AppVersion);
            uKey.SetValue("Publisher", "LiquidDock");
            uKey.SetValue("DisplayIcon", icoTarget);
            uKey.SetValue("InstallLocation", installDir);
            uKey.SetValue("UninstallString", $"\"{uninstTarget}\" --uninstall");
            uKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    private static void RunUninstall()
    {
        var confirm = MessageBox.Show(
            "Uninstall LiquidDock and restore the Windows taskbar?",
            "Uninstall LiquidDock",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        StopRunningApp();

        try { File.Delete(GetStartMenuShortcutPath()); } catch { }
        try { File.Delete(GetDesktopShortcutPath()); } catch { }
        try
        {
            using var rk = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            rk?.DeleteValue(AppName, throwOnMissingValue: false);
        }
        catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); } catch { }

        string installDir = GetInstallDir();
        try { File.Delete(Path.Combine(installDir, "LiquidDock.exe")); } catch { }
        try { File.Delete(Path.Combine(installDir, "app.ico")); } catch { }

        MessageBox.Show("LiquidDock has been uninstalled.", "LiquidDock", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void ExtractResource(string logicalName, string destPath)
    {
        var asm = Assembly.GetExecutingAssembly();
        using Stream stream = asm.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Missing embedded payload: {logicalName}");
        using FileStream fs = File.Create(destPath);
        stream.CopyTo(fs);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    private static void CreateShortcut(string lnkPath, string targetExe, string iconPath, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(targetExe);
        link.SetWorkingDirectory(Path.GetDirectoryName(targetExe) ?? string.Empty);
        link.SetIconLocation(iconPath, 0);
        link.SetDescription(description);
        ((IPersistFile)link).Save(lnkPath, false);
    }
}

internal sealed class SetupForm : Form
{
    private readonly CheckBox _desktopChk;
    private readonly CheckBox _startupChk;
    private readonly Button _installBtn;
    private readonly Label _statusLbl;

    public SetupForm()
    {
        Text = "LiquidDock Setup";
        Size = new Size(460, 340);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(18, 18, 22);
        ForeColor = Color.FromArgb(244, 244, 245);
        Font = new Font("Segoe UI", 9.5f);

        try
        {
            using var icoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LiquidDockSetup.app.ico");
            if (icoStream != null) Icon = new Icon(icoStream);
        }
        catch { }

        var logoBox = new PictureBox
        {
            Size = new Size(64, 64),
            Location = new Point(28, 24),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent
        };
        try
        {
            using var pngStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LiquidDockSetup.app-logo.png");
            if (pngStream != null) logoBox.Image = Image.FromStream(pngStream);
        }
        catch { }
        Controls.Add(logoBox);

        Controls.Add(new Label
        {
            Text = "LiquidDock Setup",
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(108, 26)
        });

        Controls.Add(new Label
        {
            Text = "Compact macOS-style Dock & Dynamic Media Notch for Windows 11",
            ForeColor = Color.FromArgb(161, 161, 170),
            AutoSize = false,
            Size = new Size(320, 36),
            Location = new Point(110, 58)
        });

        Controls.Add(new Label
        {
            Text = $"Install folder: {Program.GetInstallDir()}",
            ForeColor = Color.FromArgb(130, 130, 142),
            Font = new Font("Consolas", 8.5f),
            AutoSize = false,
            Size = new Size(396, 22),
            Location = new Point(28, 112)
        });

        _desktopChk = new CheckBox
        {
            Text = "Create Desktop shortcut",
            Checked = true,
            AutoSize = true,
            Location = new Point(30, 148),
            ForeColor = Color.FromArgb(230, 230, 236)
        };
        Controls.Add(_desktopChk);

        _startupChk = new CheckBox
        {
            Text = "Start LiquidDock automatically with Windows",
            Checked = true,
            AutoSize = true,
            Location = new Point(30, 178),
            ForeColor = Color.FromArgb(230, 230, 236)
        };
        Controls.Add(_startupChk);

        _statusLbl = new Label
        {
            Text = "Ready to install.",
            ForeColor = Color.FromArgb(148, 163, 184),
            AutoSize = false,
            Size = new Size(396, 22),
            Location = new Point(28, 214)
        };
        Controls.Add(_statusLbl);

        _installBtn = new Button
        {
            Text = "Install & Launch",
            Size = new Size(160, 38),
            Location = new Point(264, 248),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(255, 106, 61),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _installBtn.FlatAppearance.BorderSize = 0;
        _installBtn.Click += InstallBtn_Click;
        Controls.Add(_installBtn);
    }

    private void InstallBtn_Click(object? sender, EventArgs e)
    {
        _installBtn.Enabled = false;
        _statusLbl.Text = "Installing LiquidDock...";
        Refresh();

        try
        {
            Program.InstallApp(_desktopChk.Checked, _startupChk.Checked);
            string exePath = Path.Combine(Program.GetInstallDir(), "LiquidDock.exe");
            Process.Start(new ProcessStartInfo { FileName = exePath, UseShellExecute = true });
            _statusLbl.Text = "Installed and launched!";
            Close();
        }
        catch (Exception ex)
        {
            _installBtn.Enabled = true;
            _statusLbl.Text = "Install failed.";
            MessageBox.Show(ex.Message, "Install Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
