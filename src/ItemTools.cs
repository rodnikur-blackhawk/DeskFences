using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace DeskFences
{
    /// <summary>Things shared by sections and the desktop layer: in-place rename and the item context menu.</summary>
    internal static class ItemTools
    {
        static readonly HashSet<string> alwaysHidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".lnk", ".url", ".appref-ms", ".website" };

        public static bool ExtensionHidden(FsItem it, bool showExtensions)
        {
            if (it.IsDir || string.IsNullOrEmpty(it.Ext)) return false;
            if (alwaysHidden.Contains(it.Ext)) return true;
            return !showExtensions && Path.GetFileNameWithoutExtension(it.Name).Length > 0;
        }

        /// <summary>Replaces the item's label with a text box; Enter / click elsewhere renames, Esc cancels.</summary>
        public static void BeginRename(FsItem it, bool showExtensions, Window owner)
        {
            var label = it.Label;
            if (label == null) return;
            var panel = label.Parent as Panel;
            if (panel == null) return;
            bool hideExt = ExtensionHidden(it, showExtensions);
            string editable = hideExt ? Path.GetFileNameWithoutExtension(it.Name) : it.Name;

            var box = new TextBox
            {
                Text = editable,
                FontSize = label.FontSize,
                Padding = new Thickness(3, 1, 3, 1),
                TextWrapping = label.TextWrapping,
                TextAlignment = label.TextAlignment,
                VerticalAlignment = VerticalAlignment.Center,
                MaxHeight = 60
            };
            Grid.SetColumn(box, Grid.GetColumn(label));
            int idx = panel.Children.IndexOf(label);
            label.Visibility = Visibility.Collapsed;
            panel.Children.Insert(idx + 1, box);

            bool done = false;
            Action<bool> finish = commit =>
            {
                if (done) return;
                done = true;
                string text = box.Text.Trim();
                panel.Children.Remove(box);
                label.Visibility = Visibility.Visible;
                if (!commit || text.Length == 0 || text == editable) return;
                if (text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    System.Media.SystemSounds.Beep.Play();
                    return;
                }
                string newName = hideExt ? text + Path.GetExtension(it.Name) : text;
                App.Instance.RenameItem(it.Path, newName);
            };
            box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { finish(true); e.Handled = true; }
                else if (e.Key == Key.Escape) { finish(false); e.Handled = true; }
            };
            box.LostKeyboardFocus += delegate { finish(true); };

            owner.Activate();
            owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                box.Focus();
                Keyboard.Focus(box);
                box.SelectAll();
            }), DispatcherPriority.Input);
        }

        /// <summary>Context menu for one or more items (sections and desktop layer).</summary>
        public static ContextMenu BuildMenu(FsItem it, List<FsItem> sel, FenceConfig owner, Action openSelected, Action rename, bool isDesktopItem)
        {
            var host = App.Instance;
            bool single = sel.Count <= 1;
            var paths = sel.Select(i => i.Path).ToArray();
            if (paths.Length == 0) paths = new[] { it.Path };
            var m = new ContextMenu();
            var open = Ui.MI(L.T("Відкрити"), "", openSelected, "Enter");
            open.FontWeight = FontWeights.SemiBold;
            m.Items.Add(open);
            if (single && it.IsDir) m.Items.Add(Ui.MI(L.T("Відкрити в Провіднику"), "", () => Shell.OpenInExplorer(it.Path)));
            if (single && !it.IsDir) m.Items.Add(Ui.MI(L.T("Відкрити за допомогою…"), "", () => Shell.OpenWith(it.Path)));
            string linkTarget = single && !it.IsDir ? Shell.LinkFileTarget(it.Path, it.Modified) : null;
            if (linkTarget != null)
                m.Items.Add(Ui.MI(L.T("Відкрити розташування файлу"), "", () => Shell.ShowInExplorer(linkTarget)));
            if (single) m.Items.Add(Ui.MI(L.T("Показати в Провіднику"), "", () => Shell.ShowInExplorer(it.Path)));

            if (isDesktopItem)
            {
                var move = Ui.MI(L.T("Перемістити в розділ"), "", null);
                if (owner != null)
                    move.Items.Add(Ui.MI(L.T("На робочий стіл"), "", () => host.PlaceLoose(paths, null, null)));
                var others = host.DesktopFences().Where(f => f != owner).ToList();
                if (owner != null && others.Count > 0) move.Items.Add(new Separator());
                foreach (var f in others)
                {
                    var target = f;
                    move.Items.Add(Ui.MI(f.Title, DesktopIndex.RuleGlyph(f.Rule), () => host.AssignToFence(paths, target, true)));
                }
                if (move.Items.Count > 0) m.Items.Add(move);
            }
            else if (App.IsSectionFolder(Path.GetDirectoryName(it.Path.TrimEnd('\\'))))
            {
                // A section with its own folder: moving = a real file move (the desktop is the Windows one).
                string here = Path.GetDirectoryName(it.Path.TrimEnd('\\'));
                var move = Ui.MI(L.T("Перемістити в розділ"), "", null);
                move.Items.Add(Ui.MI(L.T("На робочий стіл"), "", () => Shell.FileOp(Shell.FO_MOVE, paths, host.Desktop.UserDir)));
                var others = host.Config.Fences.Where(f => !f.IsDesktop && App.IsSectionFolder(f.Folder) && !Shell.PathEq(f.Folder, here)).ToList();
                if (others.Count > 0) move.Items.Add(new Separator());
                foreach (var f in others)
                {
                    var target = f.Folder;
                    move.Items.Add(Ui.MI(f.Title, "", () => Shell.FileOp(Shell.FO_MOVE, paths, target)));
                }
                m.Items.Add(move);
            }

            m.Items.Add(new Separator());
            m.Items.Add(Ui.MI(L.T("Вирізати"), "", () => Shell.SetClipboardFiles(paths, true), "Ctrl+X"));
            m.Items.Add(Ui.MI(L.T("Копіювати"), "", () => Shell.SetClipboardFiles(paths, false), "Ctrl+C"));
            m.Items.Add(Ui.MI(L.T("Копіювати шлях"), "", () =>
            {
                try { Clipboard.SetText(string.Join(Environment.NewLine, paths.Select(p => "\"" + p + "\""))); } catch { }
            }));
            m.Items.Add(new Separator());
            if (single) m.Items.Add(Ui.MI(L.T("Перейменувати"), "", rename, "F2"));
            m.Items.Add(Ui.MI(L.T("Видалити"), "", () => Shell.FileOp(Shell.FO_DELETE, paths, null), "Del"));
            if (single) m.Items.Add(Ui.MI(L.T("Властивості"), "", () => Shell.Properties(it.Path), "Alt+Enter"));
            return m;
        }
    }
}
