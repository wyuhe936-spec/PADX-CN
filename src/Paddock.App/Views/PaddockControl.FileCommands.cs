using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.VisualBasic.FileIO;
using Paddock.App.Helpers;
using Paddock.App.Services;
using Paddock.App.ViewModels;
using Paddock.Core.Services;

namespace Paddock.App.Views;

public partial class PaddockControl
{
    private const string ClipboardDropEffect = "Preferred DropEffect";
    private const string ClipboardSourcePad = "padx source pad";
    private const int CopyEffect = 1;
    private const int MoveEffect = 2;
    private IconViewModel? _keyboardIcon;
    private bool _pasteInProgress;

    private bool HandleFileShortcut(Key key, ModifierKeys modifiers)
    {
        return (key, modifiers) switch
        {
            (Key.Delete, ModifierKeys.None) or (Key.D, ModifierKeys.Control) => RunFileAction(() => DeleteSelected(false)),
            (Key.Delete, ModifierKeys.Shift) => RunFileAction(() => DeleteSelected(true)),
            (Key.C, ModifierKeys.Control) or (Key.Insert, ModifierKeys.Control) => RunFileAction(() => CopySelection(false)),
            (Key.X, ModifierKeys.Control) => RunFileAction(() => CopySelection(true)),
            (Key.V, ModifierKeys.Control) or (Key.Insert, ModifierKeys.Shift) => RunFileAction(PasteSelection),
            (Key.F2, ModifierKeys.None) => RunFileAction(RenameSelected),
            (Key.Space, ModifierKeys.None) => RunFileAction(() =>
            {
                if (CurrentKeyboardIcon() is { IsSelected: true } icon)
                    QuickPreview.Open(icon.FullPath);
                else if (SelectedPaths().FirstOrDefault() is { } path)
                    QuickPreview.Open(path);
            }),
            (Key.Enter, ModifierKeys.None) => RunFileAction(OpenSelected),
            (Key.Enter, ModifierKeys.Alt) => RunFileAction(ShowProperties),
            (Key.F10, ModifierKeys.Shift) or (Key.Apps, ModifierKeys.None) => RunFileAction(OpenKeyboardMenu),
            (Key.N, ModifierKeys.Control | ModifierKeys.Shift) => RunFileAction(CreateFolder),
            (Key.F5, ModifierKeys.None) or (Key.R, ModifierKeys.Control) => RunFileAction(RefreshDesktopReferences),
            _ => MoveKeyboardSelection(key, modifiers),
        };
    }

    private static bool RunFileAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException
                                   or InvalidOperationException or ArgumentException)
        {
            Log.Warn($"Desktop file command failed: {ex.Message}");
            DigitalDialog.Inform("File operation failed", ex.Message);
        }

        return true;
    }

    private bool MoveKeyboardSelection(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & ~(ModifierKeys.Control | ModifierKeys.Shift)) != 0)
            return false;

        var icons = ViewModel.Icons;
        var current = CurrentKeyboardIcon();
        if (key == Key.Space && modifiers == ModifierKeys.Control)
        {
            if (current is not null)
                UpdateIconSelection(current, toggle: true, extend: false);
            return true;
        }

        var index = current is null ? -1 : icons.IndexOf(current);
        var columns = ViewModel.ListView ? 1 : Math.Max(1, (int)(IconScroll.ViewportWidth / (ViewModel.IconCellWidth + 4)));
        var rows = Math.Max(1, (int)(IconScroll.ViewportHeight / (ViewModel.IconCellHeight + 4)));
        var next = key switch
        {
            Key.Left => Math.Max(0, index) - 1,
            Key.Right => index + 1,
            Key.Up => Math.Max(0, index) - columns,
            Key.Down => index < 0 ? 0 : index + columns,
            Key.Home => 0,
            Key.End => icons.Count - 1,
            Key.PageUp => Math.Max(0, index) - columns * rows,
            Key.PageDown => index < 0 ? 0 : index + columns * rows,
            _ => int.MinValue,
        };

        if (next == int.MinValue)
            return false;
        if (icons.Count == 0)
            return true;

        var icon = icons[Math.Clamp(next, 0, icons.Count - 1)];
        SetKeyboardIcon(icon);
        if (modifiers.HasFlag(ModifierKeys.Shift))
            UpdateIconSelection(icon, modifiers.HasFlag(ModifierKeys.Control), extend: true);
        else if (!modifiers.HasFlag(ModifierKeys.Control))
            SelectOnly(icon);

        (IconItems.ItemContainerGenerator.ContainerFromItem(icon) as FrameworkElement)?.BringIntoView();
        return true;
    }

    private IconViewModel? CurrentKeyboardIcon()
        => _keyboardIcon is { } icon && ViewModel.Icons.Contains(icon)
            ? icon
            : ViewModel.Icons.FirstOrDefault(item => item.IsSelected);

    private void SetKeyboardIcon(IconViewModel? icon)
    {
        if (_keyboardIcon is not null)
            _keyboardIcon.HasKeyboardCursor = false;

        _keyboardIcon = icon;
        if (_keyboardIcon is not null)
            _keyboardIcon.HasKeyboardCursor = true;
    }

    private void OpenSelected()
    {
        foreach (var icon in ViewModel.Icons.Where(item => item.IsSelected).ToArray())
            icon.Launch();
    }

    private void RenameSelected()
    {
        var icons = ViewModel.Icons;
        var selected = icons.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        // Like Explorer: F2 edits the item with the keyboard cursor — even when
        // several are selected — and leaves just that item selected.
        var target = CurrentKeyboardIcon() ?? selected[0];
        if (!IsOrdinaryFile(target.FullPath))
            return;

        if (selected.Count != 1 || !target.IsSelected)
            SelectOnly(target);

        BeginIconRename(target);
    }

    private void ShowProperties()
    {
        if (CurrentKeyboardIcon() is { IsSelected: true } icon)
            Process.Start(new ProcessStartInfo(icon.FullPath) { UseShellExecute = true, Verb = "properties" });
    }

    private void OpenKeyboardMenu()
    {
        if (CurrentKeyboardIcon() is not { } icon)
            return;

        if (!icon.IsSelected)
            SelectOnly(icon);

        var cell = IconItems.ItemContainerGenerator.ContainerFromItem(icon) as FrameworkElement;
        if (cell is null)
            return;

        OpenIconContextMenu(icon, cell, cell.PointToScreen(new Point(cell.ActualWidth / 2, cell.ActualHeight / 2)),
            System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private static bool IsOrdinaryFile(string path)
        => !string.Equals(Path.GetDirectoryName(path), SystemIconShortcuts.Folder, StringComparison.OrdinalIgnoreCase)
           && IconStore.ItemExists(path);

    private void DeleteSelected(bool permanently)
    {
        var paths = SelectedPaths().Where(IsOrdinaryFile).ToArray();
        if (paths.Length == 0)
            return;

        if (permanently && !DigitalDialog.Confirm("Permanently delete",
                Lang.F("Permanently delete {0} item(s)? They will not go to the Recycle Bin.", paths.Length), "DELETE"))
            return;

        var option = permanently ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin;
        try
        {
            foreach (var path in paths)
            {
                if (Directory.Exists(path))
                    FileSystem.DeleteDirectory(path, UIOption.AllDialogs, option);
                else
                    FileSystem.DeleteFile(path, UIOption.AllDialogs, option);

                if (!IconStore.ItemExists(path))
                    CurrentApp.PaddockManager.RemoveIconFromPaddock(ViewModel.Id, path);
            }
        }
        catch (OperationCanceledException)
        {
            // The user cancelled the native Windows dialog.
        }
        finally
        {
            if (!permanently) CurrentApp.Host?.BinIcon.Request();
            ViewModel.RefreshIcons();
            RefreshDesktopReferences();
        }
    }

    private void CopySelection(bool cut)
    {
        var paths = SelectedPaths().Where(IsOrdinaryFile).ToArray();
        if (paths.Length == 0)
            return;

        var data = new DataObject();
        var files = new StringCollection();
        files.AddRange(paths);
        data.SetFileDropList(files);
        data.SetData(ClipboardDropEffect, new MemoryStream(BitConverter.GetBytes(cut ? MoveEffect : CopyEffect)));
        if (cut)
            data.SetData(ClipboardSourcePad, ViewModel.Id);

        Clipboard.SetDataObject(data, copy: true);
    }

    private async void PasteSelection()
    {
        if (_pasteInProgress)
            return;

        try
        {
            var data = Clipboard.GetDataObject();
            if (data?.GetData(DataFormats.FileDrop) is not string[] dropped)
                return;

            var files = dropped.Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && IsOrdinaryFile(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0)
                return;

            _pasteInProgress = true;
            var target = ViewModel;
            var app = CurrentApp;
            var targetModel = app.PaddockManager.GetPaddock(target.Id);
            var cut = ReadDropEffect(data) == MoveEffect;
            var sourcePad = cut ? data.GetData(ClipboardSourcePad) as string : null;
            var sourceModel = sourcePad is null ? null : app.PaddockManager.GetPaddock(sourcePad);
            var sourcePaths = sourceModel?.Icons.Select(icon => icon.DesktopPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var inPlace = cut ? files.Where(path => app.DesktopIconService.IsDesktopItem(path)
                                                     || sourcePaths?.Contains(path) == true).ToArray() : [];

            // Cutting desktop icons between pads changes their membership only.
            var additions = files.Except(inPlace, StringComparer.OrdinalIgnoreCase).ToArray();
            var desktop = app.DesktopIconService.DesktopRoot;
            var transferred = await Task.Run(() => TransferFiles(additions, desktop, cut));
            if (targetModel is not null && app.PaddockManager.GetPaddock(target.Id) == targetModel)
            {
                using (app.PaddockManager.DeferSave())
                {
                    if (sourcePad is not null)
                    {
                        app.PaddockManager.MoveIconsBetweenPaddocks(sourcePad, target.Id, inPlace);
                        app.Host?.RefreshPaddock(sourcePad);
                    }

                    target.AddIcons(inPlace.Concat(transferred.Paths));
                }
            }

            RefreshDesktopReferences();
            if (transferred.Errors > 0)
                DigitalDialog.Inform("Could not paste all items", Lang.F("{0} item(s) could not be pasted.", transferred.Errors));
            else if (cut && Clipboard.GetDataObject() is { } current && ReadDropEffect(current) == MoveEffect
                && current.GetData(DataFormats.FileDrop) is string[] currentFiles
                && currentFiles.SequenceEqual(dropped, StringComparer.OrdinalIgnoreCase))
                Clipboard.Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException
                                   or InvalidOperationException or ArgumentException)
        {
            Log.Warn($"Desktop paste failed: {ex.Message}");
            DigitalDialog.Inform("File operation failed", ex.Message);
        }
        finally
        {
            _pasteInProgress = false;
        }
    }

    private static int ReadDropEffect(IDataObject data)
        => data.GetData(ClipboardDropEffect) switch
        {
            MemoryStream stream when stream.Length >= sizeof(int) => BitConverter.ToInt32(stream.ToArray(), 0),
            byte[] bytes when bytes.Length >= sizeof(int) => BitConverter.ToInt32(bytes, 0),
            _ => CopyEffect,
        };

    private static (List<string> Paths, int Errors) TransferFiles(string[] sources, string desktop, bool cut)
    {
        var results = new List<string>();
        var errors = 0;
        foreach (var source in sources)
        {
            try
            {
                var directory = Directory.Exists(source);
                var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (name.Length == 0 || (directory && Path.GetFullPath(desktop + Path.DirectorySeparatorChar)
                        .StartsWith(Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase)))
                {
                    errors++;
                    continue;
                }

                var destination = AvailableName(desktop, name, directory);
                if (directory && cut)
                    FileSystem.MoveDirectory(source, destination, overwrite: false);
                else if (directory)
                    FileSystem.CopyDirectory(source, destination, overwrite: false);
                else if (cut)
                    FileSystem.MoveFile(source, destination, overwrite: false);
                else
                    FileSystem.CopyFile(source, destination, overwrite: false);

                results.Add(destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors++;
                Log.Warn($"Could not paste '{source}': {ex.Message}");
            }
        }

        return (results, errors);
    }

    private static string AvailableName(string parent, string name, bool directory)
    {
        var extension = directory ? string.Empty : Path.GetExtension(name);
        var stem = name[..(name.Length - extension.Length)];
        var candidate = Path.Combine(parent, name);
        for (var suffix = 2; IconStore.ItemExists(candidate); suffix++)
            candidate = Path.Combine(parent, $"{stem} ({suffix}){extension}");
        return candidate;
    }

    private void CreateFolder()
    {
        // Like the desktop: Ctrl+Shift+N creates "New folder" straight away and
        // opens its name for editing in place; Esc keeps the suggested name.
        var desktop = CurrentApp.DesktopIconService.DesktopRoot;
        var path = AvailableName(desktop, Lang.T("New folder"), directory: true);
        Directory.CreateDirectory(path);
        ViewModel.AddIcon(path);
        RefreshDesktopReferences();

        if (ViewModel.Icons.FirstOrDefault(icon => string.Equals(icon.FullPath, path, StringComparison.OrdinalIgnoreCase)) is not { } created)
            return;

        SelectOnly(created);
        SetKeyboardIcon(created);
        (IconItems.ItemContainerGenerator.ContainerFromItem(created) as FrameworkElement)?.BringIntoView();
        BeginIconRename(created);
    }

    private static void RefreshDesktopReferences()
    {
        CurrentApp.Host?.RefreshFromDisk();
        CurrentApp.Host?.SyncDesktopPad(announce: false);
        CurrentApp.DesktopIconService.NotifyShellOfDesktopChange();
    }
}
