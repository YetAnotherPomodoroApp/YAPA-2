using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using YAPA.Commands;
using YAPA.Shared.Contracts;
using YAPA.WPF.PluginManager;

namespace YAPA.WPF.SettingsMananger
{
    public partial class SettingsWindow
    {
        private readonly ISettings _settings;
        private readonly ISettingManager _mananger;
        private readonly IPluginManager _pluginManager;
        private readonly IDependencyInjector _container;
        private readonly IEnvironment _environment;
        public ICommand SaveCommand { get; set; }
        public ICommand CancelCommand { get; set; }
        private UserControl _settingPage = null;

        public SettingsWindow(ISettings settings, ISettingManager mananger, IPluginManager pluginManager, IDependencyInjector container, IEnvironment environment)
        {
            _settings = settings;
            _mananger = mananger;
            _pluginManager = pluginManager;
            _container = container;
            _environment = environment;
            _mananger.PropertyChanged += _mananger_PropertyChanged;

            SaveCommand = new SaveSettingsCommand(_settings);
            CancelCommand = new CancelSettingsCommand(this, _settings);

            DataContext = this;
            InitializeComponent();

            SettingsTree.SelectedItemChanged += SettingsTree_SelectedItemChanged;

            foreach (var rootSetting in _pluginManager.BuiltInPlugins.Where(x => x.SettingEditWindow != null && !x.IsHidden()))
            {
                var builtinPlugin = new TreeViewItem
                {
                    Header = rootSetting.Title,
                    IsSelected = SettingsTree.Items.IsEmpty,
                    Tag = _container.Resolve(rootSetting.SettingEditWindow)
                };

                SettingsTree.Items.Add(builtinPlugin);
            }

            //Always open: its pages are listed under it, and there is no expand arrow
            var pluginsTree = new TreeViewItem
            {
                Header = "Plugins",
                IsExpanded = true,
                Tag = _container.Resolve(typeof(PluginManagerSettingWindow))
            };

            foreach (var customSettings in _pluginManager.ActivePlugins.Where(x => x.SettingEditWindow != null))
            {
                pluginsTree.Items.Add(new TreeViewItem
                {
                    Header = customSettings.Title,
                    Tag = _container.Resolve(customSettings.SettingEditWindow)
                });
            }

            SettingsTree.Items.Add(pluginsTree);

            var aboutPage = new TreeViewItem { Header = "About", Tag = _container.Resolve(typeof(AboutPage)) };
            SettingsTree.Items.Add(aboutPage);

            foreach (TreeViewItem page in SettingsTree.Items)
            {
                YAPA.Shared.Accessible.NameExpander(page);
            }

            UpdateNotificationMessage();

            Loaded += Settings_Loaded;
            IsVisibleChanged += SettingsWindow_IsVisibleChanged;
            Closing += SettingsWindow_Closing;
        }

        private bool _closeForGood;

        //Alt+F4 or "Close window" on the taskbar behaves like the Close button: ask, then hide.
        //The window is shown again next time, and a closed WPF window can't be (crash reports from 2.0.192)
        private void SettingsWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_closeForGood)
            {
                return;
            }
            e.Cancel = true;
            //After the close is over, so the question and Hide don't run inside it
            Dispatcher.BeginInvoke(new System.Action(() => CancelCommand.Execute(null)));
        }

        //When YAPA itself closes
        public void CloseForGood()
        {
            _closeForGood = true;
            Close();
        }

        private void SettingsWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (Visibility == Visibility.Visible)
            {
                RefreshSelectedMenuItem();

                //Start on the list of pages, so the keyboard and a screen reader begin at the top
                Dispatcher.BeginInvoke(new System.Action(() => (SettingsTree.SelectedItem as TreeViewItem)?.Focus()), DispatcherPriority.Input);
            }
        }

        private void UpdateNotificationMessage()
        {
            try
            {
                RestartAppNotification.Visibility = _mananger.RestartNeeded ? Visibility.Visible : Visibility.Collapsed;

                var settingsChanged = "Restart application to apply changes";
                var updatesInstalled = "Restart application to apply updates";

                var message = settingsChanged;

                if (!string.IsNullOrEmpty(_mananger.NewVersion))
                {
                    message = updatesInstalled;
                }

                NotificationMessage.Text = message;

                if (_mananger.RestartNeeded)
                {
                    //The banner is only seen; have a screen reader say it as well, once the banner is on screen
                    Dispatcher.BeginInvoke(new System.Action(() =>
                    {
                        var peer = UIElementAutomationPeer.FromElement(NotificationMessage) ?? UIElementAutomationPeer.CreatePeerForElement(NotificationMessage);
                        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                    }), DispatcherPriority.ContextIdle);
                }
            }
            catch
            {

            }
        }

        private void Settings_Loaded(object sender, RoutedEventArgs e)
        {
            var assembly = Assembly.GetExecutingAssembly();

            Version.Text = assembly.GetName().Version.ToString(3);

            if (_environment.PreRelease())
            {
                Version.Text += " pre-release";
            }

            AutomationProperties.SetName(Version, $"Version {Version.Text}");
        }

        private void _mananger_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(_mananger.RestartNeeded)
                || e.PropertyName == nameof(_mananger.NewVersion))
            {
                UpdateNotificationMessage();
            }
        }

        private void SettingsTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            RefreshSelectedMenuItem();
        }

        private void RefreshSelectedMenuItem()
        {
            PageHost.Content = null;
            _settingPage = null;

            if (!(SettingsTree.SelectedItem is TreeViewItem treeItem))
            {
                return;
            }

            if (treeItem.Tag is IPluginSettingWindow)
            {
                ((IPluginSettingWindow)treeItem.Tag).Refresh();
            }

            if (treeItem.Tag is UserControl)
            {
                _settingPage = (UserControl)treeItem.Tag;
                //The room round the page (MaterialDesign's ScrollViewer has no padding)
                _settingPage.Margin = new Thickness(26, 22, 24, 12);
                PageHost.Content = _settingPage;
                PageHost.ScrollToTop();

                //Tab order: the list of pages, then this page, then Close and Save
                KeyboardNavigation.SetTabNavigation(_settingPage, KeyboardNavigationMode.Local);
                KeyboardNavigation.SetTabIndex(_settingPage, 1);
            }
        }

        private void Settings_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                OnMouseLeftButtonDown(e);
                DragMove();
                e.Handled = true;
            }
            catch
            {
            }
        }
    }
}
