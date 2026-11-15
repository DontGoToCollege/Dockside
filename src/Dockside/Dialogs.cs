using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Dockside.Core;
using Microsoft.Win32;

namespace Dockside;

/// <summary>The few small windows Dockside needs, built in code so each is a handful of lines.</summary>
public static class Dialogs
{
    static Window Make(Window owner, string title, double width)
    {
        var w = new Window
        {
            Owner = owner, Title = title, Width = width, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Background = Theme.Get("Bg"), Foreground = Theme.Get("Text"), FontFamily = owner.FontFamily, FontSize = owner.FontSize,
        };
        Theme.TitleBar(w);
        return w;
    }

    static TextBlock Text(string text, bool sub = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        Foreground = Theme.Get(sub ? "SubText" : "Text"),
    };

    static StackPanel Buttons(Window w, string okText)
    {
        var ok = new Button { Content = okText, IsDefault = true, Style = (Style)Application.Current.Resources["Primary"], Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => w.DialogResult = true;
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { ok, cancel } };
    }

    /// <summary>Asks what an app needs before installing (folders, and anything it wants agreed to). Null means cancelled.</summary>
    public static Dictionary<string, string>? Ask(Window owner, CatalogApp app)
    {
        var asked = app.Questions.Where(q => q.Kind != "generated").ToList();
        var answers = new Dictionary<string, string>();
        if (asked.Count == 0 && app.Notice == null) return answers;

        var w = Make(owner, "Install " + app.Name, 460);
        var panel = new StackPanel { Margin = new Thickness(20) };
        var boxes = new Dictionary<string, TextBox>();
        foreach (var q in asked)
        {
            panel.Children.Add(Text(q.Label));
            var box = new TextBox();
            boxes[q.Key] = box;
            if (q.Kind == "folder")
            {
                box.IsReadOnly = true;
                var pick = new Button { Content = "Choose…", Margin = new Thickness(8, 0, 0, 0) };
                pick.Click += (_, _) =>
                {
                    var dialog = new OpenFolderDialog { Title = q.Label };
                    if (dialog.ShowDialog(w) == true) box.Text = dialog.FolderName;
                };
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
                DockPanel.SetDock(pick, Dock.Right);
                row.Children.Add(pick);
                row.Children.Add(box);
                panel.Children.Add(row);
            }
            else
            {
                box.Margin = new Thickness(0, 0, 0, 14);
                panel.Children.Add(box);
            }
        }
        if (app.Notice != null) panel.Children.Add(Text(app.Notice, sub: true));

        var buttons = Buttons(w, "Install");
        var ok = (Button)buttons.Children[0];
        void Enable() => ok.IsEnabled = boxes.Values.All(b => b.Text.Trim().Length > 0);
        foreach (var b in boxes.Values) b.TextChanged += (_, _) => Enable();
        Enable();
        panel.Children.Add(buttons);
        w.Content = panel;

        if (w.ShowDialog() != true) return null;
        foreach (var (key, box) in boxes) answers[key] = box.Text.Trim();
        return answers;
    }

    /// <summary>Returns null if cancelled, otherwise whether to delete the app's saved data too.</summary>
    public static bool? ConfirmRemove(Window owner, string name)
    {
        var w = Make(owner, "Remove " + name, 440);
        var deleteData = new CheckBox { Content = "Also delete everything it saved", Foreground = Theme.Get("Text"), Margin = new Thickness(0, 0, 0, 6) };
        w.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                Text($"Remove {name} from Dockside?"),
                deleteData,
                Text("Leave this unticked and its data is kept, so installing it again picks up where you left off.", sub: true),
                Buttons(w, "Remove"),
            },
        };
        return w.ShowDialog() == true ? deleteData.IsChecked == true : null;
    }

    /// <summary>A live view of what an app is printing, for when something isn't working.</summary>
    public static void ShowActivity(Window owner, AppInfo app)
    {
        var box = new TextBox
        {
            IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(0), Padding = new Thickness(12),
        };
        var w = new Window
        {
            Owner = owner, Title = app.Name + ": activity", Width = 820, Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Theme.Get("Bg"), Content = box,
        };
        Theme.TitleBar(w);

        var cancel = new CancellationTokenSource();
        w.Closed += (_, _) => cancel.Cancel();
        void Add(string line) => w.Dispatcher.BeginInvoke(() =>
        {
            // shortcut: keeps the last ~200k characters by cutting the oldest half, upgrade to a virtualised list if apps get chattier.
            if (box.Text.Length > 200_000) box.Text = box.Text[100_000..];
            box.AppendText(line + "\n");
            box.ScrollToEnd();
        });
        _ = Follow();
        w.Show();

        async Task Follow()
        {
            try
            {
                var r = await Engine.In(["docker", "compose", "-p", app.Id, "logs", "--tail", "300", "-f"], Add, cancel.Token);
                if (!r.Ok) Add(r.Tail());
            }
            catch (OperationCanceledException) { /* window closed */ }
        }
    }
}
