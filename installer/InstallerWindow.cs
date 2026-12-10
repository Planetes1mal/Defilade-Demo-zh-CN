using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new Application();
        app.Run(new InstallerWindow());
    }
}

internal sealed class InstallerWindow : Window
{
    private static readonly Brush Ink = ColorBrush("#172F39");
    private static readonly Brush Muted = ColorBrush("#455D68");
    private static readonly Brush Surface = ColorBrush("#FFFFFF");
    private static readonly Brush Canvas = ColorBrush("#EDF2F1");
    private static readonly Brush Line = ColorBrush("#C7D5D5");
    private static readonly Brush Dark = ColorBrush("#17333D");
    private static readonly Brush Light = ColorBrush("#E1EFED");
    private static readonly Brush Amber = ColorBrush("#F3BF59");
    private static readonly Brush Error = ColorBrush("#983023");
    private static readonly Brush Success = ColorBrush("#19604F");

    private readonly Grid body = new Grid();
    private readonly StackPanel content = new StackPanel();
    private readonly StackPanel compactSteps = new StackPanel { Orientation = Orientation.Horizontal };
    private readonly StackPanel railSteps = new StackPanel();
    private readonly Border rail = new Border();
    private readonly TextBox folderField = new TextBox();
    private readonly TextBox packageField = new TextBox();
    private readonly TextBlock folderState = new TextBlock();
    private readonly TextBlock packageState = new TextBlock();
    private readonly TextBlock status = new TextBlock();
    private readonly ProgressBar progress = new ProgressBar();
    private readonly Button selectFolder;
    private readonly Button selectPackage;
    private readonly Button primary;
    private readonly Button remove;
    private readonly Button checkUpdates;
    private readonly Button guided;
    private readonly Button compact;

    private SteamLibrary.Game detected;
    private InstallerCore.Package payload;
    private InstallerCore.Receipt installed;
    private string directory;
    private bool running;
    private bool compactMode;
    private bool finished;
    private bool initialized;
    private string repository = ReleaseFeed.ProjectRepository;
    private string packageDisplay = "";

    internal InstallerWindow()
    {
        Title = "Defilade Demo 简体中文补丁安装器";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 14;
        Foreground = Ink;
        Background = Canvas;
        MinWidth = 620;
        MinHeight = 575;
        Width = 920;
        Height = 670;

        selectFolder = MakeButton("选择文件夹", false);
        selectPackage = MakeButton("选择 ZIP", false);
        primary = MakeButton("安装汉化", true);
        remove = MakeButton("卸载汉化", false);
        checkUpdates = MakeButton("检查更新", false);
        guided = MakeButton("分步版", false);
        compact = MakeButton("紧凑版", false);

        var layout = new DockPanel();
        Content = layout;
        var header = new Border { Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(28, 16, 28, 16) };
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        var headerGrid = new DockPanel();
        header.Child = headerGrid;
        var modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(modes, Dock.Right);
        headerGrid.Children.Add(modes);
        modes.Children.Add(guided);
        compact.Margin = new Thickness(8, 0, 0, 0);
        modes.Children.Add(compact);
        headerGrid.Children.Add(Text("Defilade Demo", 24, Ink, FontWeights.SemiBold));

        ConfigureBody(layout);
        SetMode(false);
        WireEvents();
        Loaded += Initialize;
    }

    private void ConfigureBody(DockPanel layout)
    {
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = body
        };
        layout.Children.Add(scroll);

        body.Margin = new Thickness(28, 24, 28, 24);
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(rail);
        Grid.SetColumn(content, 1);
        body.Children.Add(content);

        rail.Background = Dark;
        rail.CornerRadius = new CornerRadius(12);
        rail.Padding = new Thickness(22, 25, 18, 25);
        rail.Margin = new Thickness(0, 0, 24, 0);
        rail.VerticalAlignment = VerticalAlignment.Stretch;
        var railContent = new StackPanel();
        rail.Child = railContent;
        var railTitle = Text("汉化安装", 23, Surface, FontWeights.SemiBold);
        railTitle.Margin = new Thickness(0, 0, 0, 24);
        railContent.Children.Add(railTitle);
        railContent.Children.Add(railSteps);

        var title = Text("简体中文补丁", 30, Ink, FontWeights.SemiBold);
        title.Margin = new Thickness(0, 0, 0, 4);
        content.Children.Add(title);
        var detail = Text("确认游戏目录与安装包", 14, Muted, FontWeights.Normal);
        detail.Margin = new Thickness(0, 0, 0, 15);
        content.Children.Add(detail);
        compactSteps.Margin = new Thickness(0, 0, 0, 14);
        content.Children.Add(compactSteps);
        content.Children.Add(InputCard("游戏目录", folderField, selectFolder, folderState, "游戏目录"));
        content.Children.Add(InputCard("安装包", packageField, selectPackage, packageState, "本地安装包"));

        var activity = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        content.Children.Add(activity);
        status.TextWrapping = TextWrapping.Wrap;
        status.Foreground = Muted;
        status.MinHeight = 26;
        status.FontSize = 14;
        AutomationProperties.SetName(status, "操作状态");
        activity.Children.Add(status);
        progress.Height = 5;
        progress.Minimum = 0;
        progress.Maximum = 100;
        progress.Background = Line;
        progress.Foreground = Success;
        progress.Margin = new Thickness(0, 7, 0, 12);
        AutomationProperties.SetName(progress, "操作进度");
        activity.Children.Add(progress);

        var footer = new DockPanel();
        activity.Children.Add(footer);
        DockPanel.SetDock(checkUpdates, Dock.Left);
        footer.Children.Add(checkUpdates);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        remove.Margin = new Thickness(0, 0, 10, 0);
        actions.Children.Add(remove);
        actions.Children.Add(primary);
        footer.Children.Add(actions);
    }

    private static Border InputCard(string title, TextBox field, Button button, TextBlock note, string accessibleName)
    {
        var card = new Border
        {
            Background = Surface,
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var group = new StackPanel();
        card.Child = group;
        var label = Text(title, 15, Ink, FontWeights.SemiBold);
        label.Margin = new Thickness(0, 0, 0, 8);
        group.Children.Add(label);

        var controls = new DockPanel();
        group.Children.Add(controls);
        DockPanel.SetDock(button, Dock.Right);
        button.Margin = new Thickness(10, 0, 0, 0);
        controls.Children.Add(button);
        field.Foreground = Ink;
        field.Background = ColorBrush("#F3F7F6");
        field.BorderBrush = Line;
        field.BorderThickness = new Thickness(1);
        field.Padding = new Thickness(10, 7, 10, 7);
        field.VerticalContentAlignment = VerticalAlignment.Center;
        field.FontSize = 13;
        AutomationProperties.SetName(field, accessibleName);
        controls.Children.Add(field);

        note.Foreground = Muted;
        note.FontSize = 13;
        note.Margin = new Thickness(0, 7, 0, 0);
        note.TextWrapping = TextWrapping.Wrap;
        group.Children.Add(note);
        return card;
    }

    private void WireEvents()
    {
        guided.Click += (sender, args) => SetMode(false);
        compact.Click += (sender, args) => SetMode(true);
        selectFolder.Click += BrowseFolder;
        selectPackage.Click += async (sender, args) =>
        {
            if (packageField.Text != packageDisplay && !string.IsNullOrWhiteSpace(packageField.Text))
            {
                await SelectPackage(packageField.Text.Trim());
                return;
            }
            var dialog = new OpenFileDialog
            {
                Title = "选择汉化安装包",
                Filter = "汉化安装包 (*.zip)|*.zip",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(this) == true)
                await SelectPackage(dialog.FileName);
        };
        folderField.TextChanged += (sender, args) =>
        {
            if (initialized)
                RefreshDirectory();
        };
        packageField.TextChanged += (sender, args) =>
        {
            if (packageField.Text != packageDisplay)
            {
                payload = null;
                Report("等待校验本地安装包。", Muted);
                RefreshControls();
            }
        };
        packageField.KeyDown += async (sender, args) =>
        {
            string localPath = packageField.Text.Trim();
            if (args.Key == Key.Enter && !running && localPath.Length > 0 && localPath != packageDisplay)
            {
                args.Handled = true;
                await SelectPackage(localPath);
            }
        };
        checkUpdates.Click += async (sender, args) => await CheckUpdates();
        var chooseFeed = new MenuItem { Header = "选择更新来源…" };
        chooseFeed.Click += async (sender, args) =>
        {
            var choice = ChooseRepository();
            if (choice != null)
            {
                repository = choice;
                await CheckUpdates();
            }
        };
        checkUpdates.ContextMenu = new ContextMenu();
        checkUpdates.ContextMenu.Items.Add(chooseFeed);
        checkUpdates.ToolTip = "检查补丁更新。右键可选择其他更新来源。";
        primary.Click += async (sender, args) =>
        {
            if (PackageBehind()) await RepairInstalled();
            else await Apply(false);
        };
        remove.Click += async (sender, args) =>
        {
            if (MessageBox.Show(this, "从当前游戏目录卸载此汉化？已改动的文件会保留。", "卸载汉化",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await Apply(true);
        };
        Closing += (sender, args) =>
        {
            if (running)
                args.Cancel = true;
        };
    }

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        initialized = true;
        detected = SteamLibrary.Detect();
        if (detected != null)
            folderField.Text = detected.Directory;
        RefreshDirectory();
        await LoadPackage("安装器内置安装包", () =>
        {
            var data = Assembly.GetExecutingAssembly().GetManifestResourceStream("DefiladePayload.zip");
            if (data == null)
                throw new IOException("此安装器缺少内置安装包，请手动选择 ZIP。");
            return InstallerCore.ReadPackage(data);
        });
    }

    private void BrowseFolder(object sender, RoutedEventArgs args)
    {
        using (var picker = new Forms.FolderBrowserDialog
        {
            Description = "选择包含 Defilade.exe 的游戏文件夹",
            SelectedPath = directory ?? "",
            ShowNewFolderButton = false
        })
        {
            if (picker.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) == Forms.DialogResult.OK)
                folderField.Text = picker.SelectedPath;
        }
    }

    private void RefreshDirectory()
    {
        directory = null;
        installed = null;
        if (string.IsNullOrWhiteSpace(folderField.Text))
        {
            folderState.Text = "请选择安装了游戏的文件夹。";
            folderState.Foreground = Muted;
        }
        else
        {
            try
            {
                string candidate = InstallerCore.ValidateGameDirectory(folderField.Text.Trim());
                var receipt = InstallerCore.ReadReceipt(candidate);
                directory = candidate;
                installed = receipt;
                bool fromSteam = detected != null && string.Equals(candidate, detected.Directory, StringComparison.OrdinalIgnoreCase);
                string found = fromSteam ? "Steam 已检测到游戏" : "游戏目录已确认";
                if (fromSteam && !string.IsNullOrWhiteSpace(detected.Build))
                    found += " · 构建 " + detected.Build;
                folderState.Text = installed == null ? found : found + " · 已安装汉化 " + installed.version;
                folderState.Foreground = Success;
            }
            catch (Exception error)
            {
                folderState.Text = FriendlyError(error);
                folderState.Foreground = Error;
            }
        }
        RefreshControls();
    }

    private async Task SelectPackage(string path)
    {
        bool needsPublishedComponents = InstallerCore.NeedsPublishedComponents(installed);
        await LoadPackage(path, () =>
        {
            using (var feed = new ReleaseFeed())
                return feed.OpenLocalAsync(path, needsPublishedComponents).GetAwaiter().GetResult();
        });
    }

    private async Task LoadPackage(string display, Func<InstallerCore.Package> read)
    {
        SetRunning(true, "正在核对安装包的文件和校验值");
        payload = null;
        SetPackageDisplay(display);
        try
        {
            payload = await Task.Run(read);
            Report("安装包已校验。确认目录后即可执行。", Success);
        }
        catch (Exception error)
        {
            Report(FriendlyError(error), Error);
        }
        finally
        {
            SetRunning(false, null);
        }
    }

    private async Task CheckUpdates()
    {
        string target = directory;
        string current = installed == null ? (payload == null ? "0.0.0" : payload.Manifest.version) : installed.version;
        SetRunning(true, "正在查看 GitHub 的补丁发布");
        try
        {
            using (var feed = new ReleaseFeed())
            {
                var release = await feed.CheckAsync(repository, current);
                if (release.Status != ReleaseFeed.CheckStatus.UpdateAvailable)
                {
                    Report(release.Message, Muted);
                    return;
                }

                string question = target == null ? "下载补丁后选择游戏目录？" :
                    "关闭游戏后，下载并安装到以下目录？" + Environment.NewLine + target;
                if (MessageBox.Show(this, release.Message + Environment.NewLine + repository + Environment.NewLine + question,
                    "发现汉化更新", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    Report(release.Message, Muted);
                    return;
                }

                Report("正在下载并校验补丁包", Muted);
                payload = await feed.DownloadAsync(release);
                SetPackageDisplay("GitHub 发布包 · " + release.Version);
                if (target != null && directory == target)
                    await Apply(false);
                else
                    Report("补丁包已校验。请选择游戏目录后安装。", Success);
            }
        }
        catch (Exception error)
        {
            Report(FriendlyError(error) + Environment.NewLine + "也可以选择本地 ZIP。", Error);
        }
        finally
        {
            SetRunning(false, null);
        }
    }

    private bool PackageBehind()
    {
        return payload != null && installed != null && new Version(payload.Manifest.version) < new Version(installed.version);
    }

    private async Task RepairInstalled()
    {
        SetRunning(true, "正在获取已安装版本的正式补丁包");
        try
        {
            using (var feed = new ReleaseFeed())
            {
                var release = await feed.ProjectVersionAsync(installed.version);
                payload = await feed.DownloadAsync(release);
                SetPackageDisplay("GitHub 发布包 · " + release.Version);
            }
            await Apply(false);
        }
        catch (Exception error) { Report(FriendlyError(error), Error); }
        finally { SetRunning(false, null); }
    }

    private string ChooseRepository()
    {
        var dialog = new Window
        {
            Owner = this,
            Title = "选择更新来源",
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Width = 470,
            SizeToContent = SizeToContent.Height,
            FontFamily = FontFamily,
            FontSize = FontSize,
            Background = Surface
        };
        var panel = new StackPanel { Margin = new Thickness(22) };
        dialog.Content = panel;
        panel.Children.Add(Text("GitHub 仓库", 20, Ink, FontWeights.SemiBold));
        var note = Text("输入补丁维护者提供的仓库，格式为 owner/repo。", 14, Muted, FontWeights.Normal);
        note.Margin = new Thickness(0, 8, 0, 10);
        panel.Children.Add(note);
        var field = new TextBox { Text = repository, Padding = new Thickness(8), MaxLength = 150 };
        AutomationProperties.SetName(field, "GitHub 仓库");
        panel.Children.Add(field);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(actions);
        var cancel = MakeButton("取消", false);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        var accept = MakeButton("检查", true);
        accept.IsDefault = true;
        accept.Margin = new Thickness(8, 0, 0, 0);
        accept.IsEnabled = !string.IsNullOrWhiteSpace(field.Text);
        actions.Children.Add(accept);
        field.TextChanged += (sender, args) => accept.IsEnabled = !string.IsNullOrWhiteSpace(field.Text);
        accept.Click += (sender, args) => dialog.DialogResult = true;
        dialog.Loaded += (sender, args) => field.Focus();
        return dialog.ShowDialog() == true ? field.Text.Trim() : null;
    }

    private async Task Apply(bool uninstall)
    {
        var target = directory;
        var selected = payload;
        SetRunning(true, uninstall ? "正在准备卸载" : "正在准备安装");
        var reporter = new Progress<Tuple<int, string>>(tick =>
        {
            if (!running)
                return;
            progress.IsIndeterminate = false;
            if (SystemParameters.ClientAreaAnimation)
                progress.BeginAnimation(ProgressBar.ValueProperty, new DoubleAnimation(tick.Item1, TimeSpan.FromMilliseconds(180)));
            else
                progress.Value = tick.Item1;
            Report(tick.Item2, Muted);
        });
        var updates = (IProgress<Tuple<int, string>>)reporter;
        Action<int, string> report = (percent, text) => updates.Report(Tuple.Create(percent, text));
        try
        {
            var result = await Task.Run(() => uninstall
                ? InstallerCore.Uninstall(target, report)
                : InstallerCore.Install(target, selected, report));
            finished = true;
            string message = uninstall ? "汉化已卸载。" : "汉化 " + result.Version + (result.Changes == 0 ? " 已就绪。" : " 已应用，可以启动游戏。");
            if (result.Preserved.Length > 0)
                message += Environment.NewLine + "已保留修改过的文件：" + string.Join("、", result.Preserved);
            Report(message, Success);
        }
        catch (Exception error)
        {
            Report(FriendlyError(error), Error);
        }
        finally
        {
            SetRunning(false, null);
            RefreshDirectory();
        }
    }

    private void SetRunning(bool value, string message)
    {
        running = value;
        progress.BeginAnimation(ProgressBar.ValueProperty, null);
        if (value)
        {
            finished = false;
            progress.Value = 0;
            progress.IsIndeterminate = SystemParameters.ClientAreaAnimation;
            Report(message, Muted);
        }
        else
        {
            progress.IsIndeterminate = false;
            progress.Value = finished ? 100 : 0;
        }
        RefreshControls();
    }

    private void RefreshControls()
    {
        bool canModify = !running && directory != null;
        bool behind = PackageBehind();
        selectFolder.IsEnabled = !running;
        selectPackage.IsEnabled = !running;
        checkUpdates.IsEnabled = !running;
        folderField.IsReadOnly = running;
        packageField.IsReadOnly = running;
        bool pathEntered = packageField.Text != packageDisplay && !string.IsNullOrWhiteSpace(packageField.Text);
        selectPackage.Content = pathEntered ? "校验 ZIP" : "选择 ZIP";
        primary.IsEnabled = canModify && payload != null;
        remove.IsEnabled = canModify && installed != null;
        primary.Content = installed == null ? "安装汉化" : behind ? "修复已安装版本" :
            payload != null && new Version(payload.Manifest.version) > new Version(installed.version) ? "更新汉化" : "修复汉化";
        packageState.Foreground = payload == null ? Muted : Success;
        if (payload == null)
            packageState.Text = pathEntered ? "校验当前文件后即可安装或更新。" : "选择 ZIP，也可以粘贴本地安装包路径。";
        else
        {
            var versions = payload.Manifest.testedBuilds;
            packageState.Text = "汉化 " + payload.Manifest.version + " · 文件校验通过" +
                (versions == null || versions.Length == 0 ? "" : " · 实测构建 " + string.Join("、", versions));
            if (behind)
            {
                packageState.Text = "已安装汉化 " + installed.version + "。你可以检查更新，也可以重新获取该版本来修复文件。";
                packageState.Foreground = Muted;
            }
        }
        UpdateSteps();
    }

    private void SetPackageDisplay(string display)
    {
        packageDisplay = display;
        packageField.Text = display;
    }

    private void SetMode(bool compactView)
    {
        compactMode = compactView;
        Width = compactView ? 680 : 920;
        Height = compactView ? 635 : 670;
        body.ColumnDefinitions[0].Width = new GridLength(compactView ? 0 : 210);
        rail.Visibility = compactView ? Visibility.Collapsed : Visibility.Visible;
        compactSteps.Visibility = compactView ? Visibility.Visible : Visibility.Collapsed;
        SetSelected(guided, !compactView);
        SetSelected(compact, compactView);
        if (initialized && SystemParameters.ClientAreaAnimation)
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0.86, 1, TimeSpan.FromMilliseconds(180)));
        UpdateSteps();
    }

    private static void SetSelected(Button button, bool selected)
    {
        button.Background = selected ? Dark : Surface;
        button.Foreground = selected ? Surface : Ink;
    }

    private void UpdateSteps()
    {
        int step = finished ? 4 : directory == null ? 1 : payload == null ? 2 : 3;
        var panel = compactMode ? compactSteps : railSteps;
        panel.Children.Clear();
        string[] titles = { "游戏目录", "安装包", "执行" };
        for (int index = 0; index < titles.Length; index++)
        {
            int number = index + 1;
            bool current = step == number;
            Brush textColor = compactMode ? Ink : current ? Surface : Light;
            Brush badgeColor = current ? Amber : compactMode ? Light : ColorBrush("#2F505A");
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = compactMode ? new Thickness(0, 0, 16, 0) : new Thickness(0, 0, 0, 18) };
            var marker = new Border { Background = badgeColor, CornerRadius = new CornerRadius(5), Width = 27, Height = 27, Margin = new Thickness(0, 0, 8, 0) };
            var markerText = Text(step > number ? "✓" : number.ToString(), 13, compactMode || current ? Ink : Surface, FontWeights.SemiBold);
            markerText.VerticalAlignment = VerticalAlignment.Center;
            markerText.HorizontalAlignment = HorizontalAlignment.Center;
            marker.Child = markerText;
            item.Children.Add(marker);
            var label = Text(titles[index], 14, textColor, current ? FontWeights.SemiBold : FontWeights.Normal);
            label.VerticalAlignment = VerticalAlignment.Center;
            item.Children.Add(label);
            panel.Children.Add(item);
        }
    }

    private void Report(string text, Brush brush)
    {
        status.Text = text;
        status.Foreground = brush;
    }

    private static string FriendlyError(Exception error)
    {
        if (error is UnauthorizedAccessException)
            return "无法访问此路径。请检查游戏目录权限与文件状态。";
        if (error is ArgumentException || error is NotSupportedException)
            return "目录或安装包路径无效。";
        return error.Message;
    }

    private static Button MakeButton(string label, bool strong)
    {
        var button = new Button
        {
            Content = label,
            Foreground = Ink,
            Background = strong ? Amber : Surface,
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            MinHeight = 40,
            Padding = new Thickness(15, 7, 15, 7),
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand
        };
        button.Template = (ControlTemplate)XamlReader.Parse(ButtonTemplate);
        return button;
    }

    private static TextBlock Text(string value, int size, Brush brush, FontWeight weight)
    {
        return new TextBlock { Text = value, FontSize = size, Foreground = brush, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
    }

    private static Brush ColorBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private sealed class DialogOwner : Forms.IWin32Window
    {
        internal DialogOwner(IntPtr handle) { Handle = handle; }
        public IntPtr Handle { get; private set; }
    }

    private const string ButtonTemplate = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""Face"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}""
          BorderThickness=""{TemplateBinding BorderThickness}"" Padding=""{TemplateBinding Padding}"" CornerRadius=""6"">
    <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" RecognizesAccessKey=""True""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Face"" Property=""BorderBrush"" Value=""#527A80""/></Trigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True""><Setter TargetName=""Face"" Property=""BorderBrush"" Value=""#247B79""/><Setter TargetName=""Face"" Property=""BorderThickness"" Value=""2""/></Trigger>
    <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""Face"" Property=""Opacity"" Value=""0.76""/></Trigger>
    <Trigger Property=""IsEnabled"" Value=""False""><Setter TargetName=""Face"" Property=""Opacity"" Value=""0.55""/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
}
