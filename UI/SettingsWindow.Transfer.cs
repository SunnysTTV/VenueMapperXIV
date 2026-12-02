using System;
using System.IO;
using Dalamud.Bindings.ImGui;
using VenueMapper.Services;
using static VenueMapper.UI.UiScale;

namespace VenueMapper.UI;

public partial class SettingsWindow
{
    private const long MaxSettingsFileBytes = 262144;

    private SettingsPackage? pendingImport;
    private bool importFavorites = true;
    private bool importHidden = true;
    private bool importSettings = true;
    private bool importMuted = true;
    private int importListMode;
    private string? importStatus;

    private static float ButtonWidth(string label) => ImGui.CalcTextSize(label).X + Px(32f);

    private void TwoButtonRow(string label, string? description, string first, Action onFirst, string second, Action onSecond,
        System.Numerics.Vector4? color = null, bool sub = false)
    {
        var w1 = ButtonWidth(first);
        var w2 = ButtonWidth(second);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        Row(label, description, (w1 + gap + w2) / UiScale.S, () =>
        {
            if (UIConstants.AccentButton(first, color, w1)) onFirst();
            ImGui.SameLine();
            if (UIConstants.AccentButton(second, color, w2)) onSecond();
        }, sub);
    }

    private void DrawTransferRows(Configuration config)
    {
        TwoButtonRow(Lang.TransferExport, Lang.TransferExportDesc,
            $"{Lang.TransferCopyCode}##exportCopy", () => CopyExport(config),
            $"{Lang.TransferSaveFile}##exportFile", () => SaveExportFile(config));

        var importDesc = importStatus ?? Lang.TransferImportDesc;
        TwoButtonRow(Lang.TransferImport, importDesc,
            $"{Lang.TransferPaste}##importPaste", () => ReadImport(ImGui.GetClipboardText()),
            $"{Lang.TransferOpenFile}##importFile", OpenImportFile);

        if (pendingImport is { } package)
        {
            ToggleSetting("##impFav", Lang.TransferFavorites(package.Favorites.Count), null, importFavorites,
                v => importFavorites = v, sub: true, disabled: package.Favorites.Count == 0);
            ToggleSetting("##impHidden", Lang.TransferHidden(package.Hidden.Count), null, importHidden,
                v => importHidden = v, sub: true, disabled: package.Hidden.Count == 0);
            ToggleSetting("##impMuted", Lang.TransferMuted(package.MutedRules.Count), null, importMuted,
                v => importMuted = v, sub: true, disabled: package.MutedRules.Count == 0);
            ToggleSetting("##impSettings", Lang.TransferSettings(package.Settings.Count), null, importSettings,
                v => importSettings = v, sub: true, disabled: package.Settings.Count == 0);
            SegmentSetting("##impMode", Lang.TransferListMode, Lang.TransferListModeTip,
                [Lang.TransferMerge, Lang.TransferReplace], importListMode, i => importListMode = i, sub: true);
            TwoButtonRow(" ", null,
                $"{Lang.TransferApply}##importApply", () => ApplyImport(config, package),
                $"{Lang.TransferCancel}##importCancel", () =>
                {
                    pendingImport = null;
                    importStatus = null;
                }, sub: true);
        }

        if (!string.IsNullOrEmpty(config.SettingsBackup))
        {
            var when = config.SettingsBackupAt is { } at ? TimeFormat.Day(at, "ddd, MMM d") + " " + TimeFormat.Clock12Or24(at.ToLocalTime()) : "";
            ButtonSetting(Lang.TransferUndo, Lang.TransferUndoDesc(when), $"{Lang.TransferUndoButton}##importUndo",
                () => UndoImport(config), color: UIConstants.Warning);
        }
    }

    private void CopyExport(Configuration config)
    {
        ImGui.SetClipboardText(SettingsTransfer.Export(config));
        plugin.Toasts.Show(Lang.ToastSettingsCopied, ToastKind.Success, 2.5);
    }

    private void SaveExportFile(Configuration config)
    {
        var code = SettingsTransfer.Export(config);
        plugin.FileDialog.SaveFileDialog(Lang.TransferExport, $"VenueMapper{{{SettingsTransfer.FileExtension}}}", "VenueMapper",
            SettingsTransfer.FileExtension, (ok, path) =>
            {
                if (!ok || string.IsNullOrEmpty(path)) return;
                try
                {
                    if (!path.EndsWith(SettingsTransfer.FileExtension, StringComparison.OrdinalIgnoreCase))
                        path += SettingsTransfer.FileExtension;
                    File.WriteAllText(path, code + Environment.NewLine);
                    plugin.Toasts.Show(Lang.ToastSettingsSaved, ToastKind.Success, 2.5);
                }
                catch (Exception ex)
                {
                    VenueMapperPlugin.Log.Warning($"[Settings] Export file failed: {ex.Message}");
                    plugin.Toasts.Show(Lang.TransferErrFile, ToastKind.Warning, 3.5);
                }
            });
    }

    private void OpenImportFile()
    {
        plugin.FileDialog.OpenFileDialog(Lang.TransferImport, $"VenueMapper{{{SettingsTransfer.FileExtension},.txt}}", (ok, path) =>
        {
            if (!ok || string.IsNullOrEmpty(path)) return;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxSettingsFileBytes)
                {
                    SetImportError(Lang.TransferErrFile);
                    return;
                }
                ReadImport(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                VenueMapperPlugin.Log.Warning($"[Settings] Import file failed: {ex.Message}");
                SetImportError(Lang.TransferErrFile);
            }
        });
    }

    private void ReadImport(string? text)
    {
        var error = SettingsTransfer.TryParse(text, out var package);
        if (error != TransferError.None)
        {
            pendingImport = null;
            SetImportError(error switch
            {
                TransferError.Empty => Lang.TransferErrEmpty,
                TransferError.NewerVersion => Lang.TransferErrNewer,
                TransferError.NotACode => Lang.TransferErrNotCode,
                _ => Lang.TransferErrCorrupt,
            });
            return;
        }
        pendingImport = package;
        importFavorites = package.Favorites.Count > 0;
        importHidden = package.Hidden.Count > 0;
        importMuted = package.MutedRules.Count > 0;
        importSettings = package.Settings.Count > 0;
        importListMode = 0;
        importStatus = Lang.TransferReady;
    }

    private void SetImportError(string message)
    {
        importStatus = message;
        plugin.Toasts.Show(message, ToastKind.Warning, 3.5);
    }

    private void ApplyImport(Configuration config, SettingsPackage package)
    {
        var choice = new ImportChoice(importFavorites, importHidden, importSettings, importMuted,
            importListMode == 1 ? TransferMode.Replace : TransferMode.Merge);
        if (!choice.Favorites && !choice.Hidden && !choice.Settings && !choice.MutedRules)
        {
            SetImportError(Lang.TransferNothing);
            return;
        }
        var backup = SettingsTransfer.Export(config);
        SettingsTransfer.Apply(config, package, choice);
        config.SettingsBackup = backup;
        config.SettingsBackupAt = DateTime.UtcNow;
        pendingImport = null;
        importStatus = null;
        AfterImport(config);
        plugin.Toasts.Show(Lang.ToastSettingsImported, ToastKind.Success, 3.0);
    }

    private void UndoImport(Configuration config)
    {
        if (SettingsTransfer.TryParse(config.SettingsBackup, out var backup) != TransferError.None)
        {
            config.SettingsBackup = null;
            config.SettingsBackupAt = null;
            config.Save();
            SetImportError(Lang.TransferErrCorrupt);
            return;
        }
        SettingsTransfer.Apply(config, backup, new ImportChoice(true, true, true, true, TransferMode.Replace));
        config.SettingsBackup = null;
        config.SettingsBackupAt = null;
        AfterImport(config);
        plugin.Toasts.Show(Lang.ToastSettingsRestored, ToastKind.Success, 3.0);
    }

    private void AfterImport(Configuration config)
    {
        Lang.Set(config.Language);
        ChangelogData.CurrentLanguage = config.Language;
        config.Save();
    }
}
