// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using JoystickGremlin.Core.Actions;
using JoystickGremlin.Core.Actions.Keyboard;
using JoystickGremlin.Core.Actions.Macro;
using JoystickGremlin.Core.Actions.VJoy;
using JoystickGremlin.Core.Devices;
using JoystickGremlin.Core.Profile;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace JoystickGremlin.App.ViewModels;

/// <summary>
/// ViewModel for the binding editor state engine used by the controller setup page.
/// Allows the user to select a device and input, then add/remove/configure action bindings
/// for that input in the currently active profile.
/// </summary>
public sealed class BindingsPageViewModel : ViewModelBase, IDisposable
{
    private readonly IDeviceManager _deviceManager;
    private readonly IActionRegistry _actionRegistry;
    private readonly IProfileState _profileState;
    private readonly IKeyNameCatalog _keyNameCatalog;
    private readonly ILogger<BindingsPageViewModel> _logger;
    private readonly BehaviorSubject<bool> _hasProfileSubject;
    private string? _selectedKeyToAdd;
    private string? _addKeyErrorMessage;
    private bool _syncingKeyChips;

    // Selection state
    private DeviceViewModel? _selectedDevice;
    private InputDescriptorViewModel? _selectedInput;
    private BoundActionViewModel? _selectedBoundAction;
    private IActionDescriptor? _selectedNewActionType;

    // Edit form state (reflects current SelectedBoundAction config)
    private int _editVJoyDeviceId = 1;
    private int _editVJoyAxisIndex = 1;
    private int _editVJoyButtonIndex = 1;
    private int _editVJoyHatIndex = 1;
    private int _editButtonsToAxesXAxisIndex = 1;
    private int _editButtonsToAxesYAxisIndex = 2;
    private int _editDirectionalUpButtonId = 1;
    private int _editDirectionalDownButtonId = 2;
    private int _editDirectionalLeftButtonId = 3;
    private int _editDirectionalRightButtonId = 4;
    private int _editHatToAxisXAxisIndex = 1;
    private int _editHatToAxisYAxisIndex = 2;
    private string _editMacroKeys = string.Empty;
    private string _editMapToKeyboardKeys = string.Empty;
    private string _editMapToKeyboardBehavior = "Hold";
    private readonly ObservableAsPropertyHelper<string> _editMapToKeyboardBehaviorDescription;
    private readonly ObservableAsPropertyHelper<bool> _isMapToArrowKeysUpKeyUnrecognized;
    private readonly ObservableAsPropertyHelper<bool> _isMapToArrowKeysDownKeyUnrecognized;
    private readonly ObservableAsPropertyHelper<bool> _isMapToArrowKeysLeftKeyUnrecognized;
    private readonly ObservableAsPropertyHelper<bool> _isMapToArrowKeysRightKeyUnrecognized;
    private string _editMapToArrowKeysUpKey    = "Up";
    private string _editMapToArrowKeysDownKey  = "Down";
    private string _editMapToArrowKeysLeftKey  = "Left";
    private string _editMapToArrowKeysRightKey = "Right";
    private double _editVJoyButtonThreshold = 0.5;

    /// <summary>
    /// Initializes a new instance of <see cref="BindingsPageViewModel"/>.
    /// </summary>
    public BindingsPageViewModel(
        IDeviceManager deviceManager,
        IActionRegistry actionRegistry,
        IProfileState profileState,
        IKeyNameCatalog keyNameCatalog,
        ILogger<BindingsPageViewModel> logger)
    {
        _deviceManager   = deviceManager;
        _actionRegistry  = actionRegistry;
        _profileState    = profileState;
        _keyNameCatalog  = keyNameCatalog;
        _logger          = logger;
        _hasProfileSubject = new BehaviorSubject<bool>(_profileState.CurrentProfile is not null);

        Devices              = new ObservableCollection<DeviceViewModel>();
        AvailableInputs      = new ObservableCollection<InputDescriptorViewModel>();
        BoundActions         = new ObservableCollection<BoundActionViewModel>();
        AvailableActionTypes = new ObservableCollection<IActionDescriptor>();
        AvailableKeyNames    = _keyNameCatalog.AvailableKeys;
        MapToKeyboardKeyChips = new ObservableCollection<string>();

        var hasInput      = this.WhenAnyValue(x => x.SelectedInput).Select(i => i is not null);
        var hasSelection  = this.WhenAnyValue(x => x.SelectedBoundAction).Select(a => a is not null);
        var hasNewType    = this.WhenAnyValue(x => x.SelectedNewActionType).Select(t => t is not null);
        var canAdd        = hasInput.CombineLatest(hasNewType, _hasProfileSubject, (i, t, p) => i && t && p);

        AddActionCommand    = ReactiveCommand.Create(AddAction, canAdd);
        RemoveActionCommand = ReactiveCommand.Create(RemoveAction, hasSelection);
        MoveUpCommand       = ReactiveCommand.Create(MoveUp, hasSelection);
        MoveDownCommand     = ReactiveCommand.Create(MoveDown, hasSelection);
        SaveActionConfigCommand = ReactiveCommand.Create(SaveActionConfig, hasSelection);

        var canAddKey = this.WhenAnyValue(x => x.SelectedKeyToAdd)
            .Select(k => !string.IsNullOrWhiteSpace(k));
        AddKeyToMapToKeyboardCommand = ReactiveCommand.Create(AddSelectedKeyToMapToKeyboard, canAddKey);
        RemoveKeyFromMapToKeyboardCommand = ReactiveCommand.Create<string>(RemoveKeyFromMapToKeyboard);

        // Caption under the behavior picker follows the selected behavior.
        _editMapToKeyboardBehaviorDescription = this
            .WhenAnyValue(x => x.EditMapToKeyboardBehavior)
            .Select(v => MapToKeyboardBehaviors.FirstOrDefault(o => o.Value == v)?.Description ?? string.Empty)
            .ToProperty(this, x => x.EditMapToKeyboardBehaviorDescription);

        // Arrow-direction key fields are free-typed with no confirm step, so validity is
        // surfaced as a reactive ⚠ indicator rather than blocking keystrokes. A blank
        // value is not flagged - it means "direction disabled" (see the caption in the
        // config panel).
        _isMapToArrowKeysUpKeyUnrecognized = this
            .WhenAnyValue(x => x.EditMapToArrowKeysUpKey)
            .Select(k => k.Length > 0 && !IsRecognizedKeyName(k))
            .ToProperty(this, x => x.IsMapToArrowKeysUpKeyUnrecognized);
        _isMapToArrowKeysDownKeyUnrecognized = this
            .WhenAnyValue(x => x.EditMapToArrowKeysDownKey)
            .Select(k => k.Length > 0 && !IsRecognizedKeyName(k))
            .ToProperty(this, x => x.IsMapToArrowKeysDownKeyUnrecognized);
        _isMapToArrowKeysLeftKeyUnrecognized = this
            .WhenAnyValue(x => x.EditMapToArrowKeysLeftKey)
            .Select(k => k.Length > 0 && !IsRecognizedKeyName(k))
            .ToProperty(this, x => x.IsMapToArrowKeysLeftKeyUnrecognized);
        _isMapToArrowKeysRightKeyUnrecognized = this
            .WhenAnyValue(x => x.EditMapToArrowKeysRightKey)
            .Select(k => k.Length > 0 && !IsRecognizedKeyName(k))
            .ToProperty(this, x => x.IsMapToArrowKeysRightKeyUnrecognized);

        // Rebuild inputs when device selection changes
        _ = this.WhenAnyValue(x => x.SelectedDevice)
            .Subscribe(OnSelectedDeviceChanged);

        // Rebuild bound-action list when input changes
        _ = this.WhenAnyValue(x => x.SelectedInput)
            .Subscribe(_ => RebuildBoundActions());

        // Populate edit form when selected action changes
        _ = this.WhenAnyValue(x => x.SelectedBoundAction)
            .Subscribe(OnSelectedBoundActionChanged);

        _profileState.ProfileChanged += OnProfileChanged;
    }

    // ─── Collections ───────────────────────────────────────────────────────────

    /// <summary>Gets the list of connected physical devices.</summary>
    public ObservableCollection<DeviceViewModel> Devices { get; }

    /// <summary>Gets the available inputs for the selected device.</summary>
    public ObservableCollection<InputDescriptorViewModel> AvailableInputs { get; }

    /// <summary>Gets the bound actions for the selected input in the current profile.</summary>
    public ObservableCollection<BoundActionViewModel> BoundActions { get; }

    /// <summary>Gets the action types available for adding.</summary>
    public ObservableCollection<IActionDescriptor> AvailableActionTypes { get; }

    // ─── Selection Properties ───────────────────────────────────────────────────

    /// <summary>Gets or sets the selected device.</summary>
    public DeviceViewModel? SelectedDevice
    {
        get => _selectedDevice;
        set => this.RaiseAndSetIfChanged(ref _selectedDevice, value);
    }

    /// <summary>Gets or sets the selected input descriptor.</summary>
    public InputDescriptorViewModel? SelectedInput
    {
        get => _selectedInput;
        set => this.RaiseAndSetIfChanged(ref _selectedInput, value);
    }

    /// <summary>Gets or sets the selected bound action.</summary>
    public BoundActionViewModel? SelectedBoundAction
    {
        get => _selectedBoundAction;
        set => this.RaiseAndSetIfChanged(ref _selectedBoundAction, value);
    }

    /// <summary>Gets or sets the action type to add via <see cref="AddActionCommand"/>.</summary>
    public IActionDescriptor? SelectedNewActionType
    {
        get => _selectedNewActionType;
        set => this.RaiseAndSetIfChanged(ref _selectedNewActionType, value);
    }

    /// <summary>Gets whether a profile is currently loaded.</summary>
    public bool HasProfile => _profileState.CurrentProfile is not null;

    // ─── Config Form Properties ─────────────────────────────────────────────────

    /// <summary>Gets or sets the vJoy device ID for the selected vJoy action.</summary>
    public int EditVJoyDeviceId
    {
        get => _editVJoyDeviceId;
        set => this.RaiseAndSetIfChanged(ref _editVJoyDeviceId, value);
    }

    /// <summary>Gets or sets the vJoy axis index for the selected vJoy-axis action.</summary>
    public int EditVJoyAxisIndex
    {
        get => _editVJoyAxisIndex;
        set => this.RaiseAndSetIfChanged(ref _editVJoyAxisIndex, value);
    }

    /// <summary>Gets or sets the vJoy button index for the selected vJoy-button action.</summary>
    public int EditVJoyButtonIndex
    {
        get => _editVJoyButtonIndex;
        set => this.RaiseAndSetIfChanged(ref _editVJoyButtonIndex, value);
    }

    /// <summary>Gets or sets the vJoy hat index for the selected vJoy-hat action.</summary>
    public int EditVJoyHatIndex
    {
        get => _editVJoyHatIndex;
        set => this.RaiseAndSetIfChanged(ref _editVJoyHatIndex, value);
    }

    /// <summary>Gets or sets the X axis index for the selected buttons-to-axes action.</summary>
    public int EditButtonsToAxesXAxisIndex
    {
        get => _editButtonsToAxesXAxisIndex;
        set => this.RaiseAndSetIfChanged(ref _editButtonsToAxesXAxisIndex, value);
    }

    /// <summary>Gets or sets the Y axis index for the selected buttons-to-axes action.</summary>
    public int EditButtonsToAxesYAxisIndex
    {
        get => _editButtonsToAxesYAxisIndex;
        set => this.RaiseAndSetIfChanged(ref _editButtonsToAxesYAxisIndex, value);
    }

    /// <summary>Gets or sets the X axis index for the selected hat-to-axis action (0 = disabled).</summary>
    public int EditHatToAxisXAxisIndex
    {
        get => _editHatToAxisXAxisIndex;
        set => this.RaiseAndSetIfChanged(ref _editHatToAxisXAxisIndex, value);
    }

    /// <summary>Gets or sets the Y axis index for the selected hat-to-axis action (0 = disabled).</summary>
    public int EditHatToAxisYAxisIndex
    {
        get => _editHatToAxisYAxisIndex;
        set => this.RaiseAndSetIfChanged(ref _editHatToAxisYAxisIndex, value);
    }

    /// <summary>Gets or sets the source button ID used for the Up direction.</summary>
    public int EditDirectionalUpButtonId
    {
        get => _editDirectionalUpButtonId;
        set => this.RaiseAndSetIfChanged(ref _editDirectionalUpButtonId, value);
    }

    /// <summary>Gets or sets the source button ID used for the Down direction.</summary>
    public int EditDirectionalDownButtonId
    {
        get => _editDirectionalDownButtonId;
        set => this.RaiseAndSetIfChanged(ref _editDirectionalDownButtonId, value);
    }

    /// <summary>Gets or sets the source button ID used for the Left direction.</summary>
    public int EditDirectionalLeftButtonId
    {
        get => _editDirectionalLeftButtonId;
        set => this.RaiseAndSetIfChanged(ref _editDirectionalLeftButtonId, value);
    }

    /// <summary>Gets or sets the source button ID used for the Right direction.</summary>
    public int EditDirectionalRightButtonId
    {
        get => _editDirectionalRightButtonId;
        set => this.RaiseAndSetIfChanged(ref _editDirectionalRightButtonId, value);
    }

    /// <summary>Gets or sets the comma-separated key names for the macro action config form.</summary>
    public string EditMacroKeys
    {
        get => _editMacroKeys;
        set => this.RaiseAndSetIfChanged(ref _editMacroKeys, value);
    }

    /// <summary>Gets or sets the comma-separated key names for the map-to-keyboard action config form.</summary>
    public string EditMapToKeyboardKeys
    {
        get => _editMapToKeyboardKeys;
        set
        {
            this.RaiseAndSetIfChanged(ref _editMapToKeyboardKeys, value);
            SyncKeyChipsFromString();
        }
    }

    /// <summary>Gets the full catalog of key names available for the map-to-keyboard picker.</summary>
    public IReadOnlyList<string> AvailableKeyNames { get; }

    /// <summary>Gets the chip list reflecting the current keys parsed from <see cref="EditMapToKeyboardKeys"/>.</summary>
    public ObservableCollection<string> MapToKeyboardKeyChips { get; }

    /// <summary>Gets or sets the key name currently chosen in the picker (not yet added to the chip list).</summary>
    public string? SelectedKeyToAdd
    {
        get => _selectedKeyToAdd;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedKeyToAdd, value);
            AddKeyErrorMessage = null;
        }
    }

    /// <summary>
    /// Gets the error shown next to the "+ Add" button when <see cref="SelectedKeyToAdd"/>
    /// did not resolve to a recognized key name. Cleared as soon as the field changes again.
    /// </summary>
    public string? AddKeyErrorMessage
    {
        get => _addKeyErrorMessage;
        private set => this.RaiseAndSetIfChanged(ref _addKeyErrorMessage, value);
    }

    /// <summary>Gets or sets the behavior string for the map-to-keyboard action (Hold/Toggle/PressOnly/ReleaseOnly).</summary>
    public string EditMapToKeyboardBehavior
    {
        get => _editMapToKeyboardBehavior;
        set => this.RaiseAndSetIfChanged(ref _editMapToKeyboardBehavior, value);
    }

    /// <summary>
    /// Gets the plain-language description of the currently selected map-to-keyboard
    /// behavior, shown as a caption under the behavior picker.
    /// </summary>
    public string EditMapToKeyboardBehaviorDescription => _editMapToKeyboardBehaviorDescription.Value;

    /// <summary>Gets or sets the key name fired for the Up direction (map-to-arrow-keys action).</summary>
    public string EditMapToArrowKeysUpKey
    {
        get => _editMapToArrowKeysUpKey;
        set => this.RaiseAndSetIfChanged(ref _editMapToArrowKeysUpKey, (value ?? string.Empty).Trim());
    }

    /// <summary>Gets whether <see cref="EditMapToArrowKeysUpKey"/> is non-blank but not a recognized key name.</summary>
    public bool IsMapToArrowKeysUpKeyUnrecognized => _isMapToArrowKeysUpKeyUnrecognized.Value;

    /// <summary>Gets or sets the key name fired for the Down direction (map-to-arrow-keys action).</summary>
    public string EditMapToArrowKeysDownKey
    {
        get => _editMapToArrowKeysDownKey;
        set => this.RaiseAndSetIfChanged(ref _editMapToArrowKeysDownKey, (value ?? string.Empty).Trim());
    }

    /// <summary>Gets whether <see cref="EditMapToArrowKeysDownKey"/> is non-blank but not a recognized key name.</summary>
    public bool IsMapToArrowKeysDownKeyUnrecognized => _isMapToArrowKeysDownKeyUnrecognized.Value;

    /// <summary>Gets or sets the key name fired for the Left direction (map-to-arrow-keys action).</summary>
    public string EditMapToArrowKeysLeftKey
    {
        get => _editMapToArrowKeysLeftKey;
        set => this.RaiseAndSetIfChanged(ref _editMapToArrowKeysLeftKey, (value ?? string.Empty).Trim());
    }

    /// <summary>Gets whether <see cref="EditMapToArrowKeysLeftKey"/> is non-blank but not a recognized key name.</summary>
    public bool IsMapToArrowKeysLeftKeyUnrecognized => _isMapToArrowKeysLeftKeyUnrecognized.Value;

    /// <summary>Gets or sets the key name fired for the Right direction (map-to-arrow-keys action).</summary>
    public string EditMapToArrowKeysRightKey
    {
        get => _editMapToArrowKeysRightKey;
        set => this.RaiseAndSetIfChanged(ref _editMapToArrowKeysRightKey, (value ?? string.Empty).Trim());
    }

    /// <summary>Gets whether <see cref="EditMapToArrowKeysRightKey"/> is non-blank but not a recognized key name.</summary>
    public bool IsMapToArrowKeysRightKeyUnrecognized => _isMapToArrowKeysRightKeyUnrecognized.Value;

    /// <summary>Gets the available behavior options for the map-to-keyboard action.</summary>
    public static IReadOnlyList<KeyBehaviorOption> MapToKeyboardBehaviors => KeyBehaviorOption.All;

    /// <summary>Gets or sets the axis-to-button press threshold (0–1) for the vJoy-button action.</summary>
    public double EditVJoyButtonThreshold
    {
        get => _editVJoyButtonThreshold;
        set
        {
            var normalizedValue = Math.Round(Math.Clamp(value, 0.0, 1.0), 2, MidpointRounding.AwayFromZero);
            this.RaiseAndSetIfChanged(ref _editVJoyButtonThreshold, normalizedValue);
        }
    }

    // ─── Visibility Helpers ─────────────────────────────────────────────────────

    /// <summary>Gets whether the vJoy axis config section should be shown.</summary>
    public bool ShowVJoyAxisConfig => SelectedBoundAction?.IsVJoyAxis ?? false;

    /// <summary>Gets whether the vJoy button config section should be shown.</summary>
    public bool ShowVJoyButtonConfig => SelectedBoundAction?.IsVJoyButton ?? false;

    /// <summary>Gets whether the vJoy hat config section should be shown.</summary>
    public bool ShowVJoyHatConfig => SelectedBoundAction?.IsVJoyHat ?? false;

    /// <summary>Gets whether the macro config section should be shown.</summary>
    public bool ShowMacroConfig => SelectedBoundAction?.IsMacro ?? false;

    /// <summary>Gets whether the map-to-keyboard config section should be shown.</summary>
    public bool ShowMapToKeyboardConfig => SelectedBoundAction?.IsMapToKeyboard ?? false;

    /// <summary>Gets whether the buttons-to-hat config section should be shown.</summary>
    public bool ShowButtonsToHatConfig => SelectedBoundAction?.IsButtonsToHat ?? false;

    /// <summary>Gets whether the buttons-to-axes config section should be shown.</summary>
    public bool ShowButtonsToAxesConfig => SelectedBoundAction?.IsButtonsToAxes ?? false;

    /// <summary>Gets whether the hat-to-axis config section should be shown.</summary>
    public bool ShowHatToAxisConfig => SelectedBoundAction?.IsHatToAxis ?? false;

    /// <summary>Gets whether the map-to-arrow-keys config section should be shown.</summary>
    public bool ShowMapToArrowKeysConfig => SelectedBoundAction?.IsMapToArrowKeys ?? false;

    /// <summary>Gets whether any config section is visible (i.e. an action is selected).</summary>
    public bool ShowConfigPanel => SelectedBoundAction is not null;

    // ─── Commands ───────────────────────────────────────────────────────────────

    /// <summary>Gets the command that adds a new action to the selected input's binding.</summary>
    public ReactiveCommand<Unit, Unit> AddActionCommand { get; }

    /// <summary>Gets the command that removes the selected bound action.</summary>
    public ReactiveCommand<Unit, Unit> RemoveActionCommand { get; }

    /// <summary>Gets the command that moves the selected action up in the list.</summary>
    public ReactiveCommand<Unit, Unit> MoveUpCommand { get; }

    /// <summary>Gets the command that moves the selected action down in the list.</summary>
    public ReactiveCommand<Unit, Unit> MoveDownCommand { get; }

    /// <summary>Gets the command that saves the current config form into the selected action.</summary>
    public ReactiveCommand<Unit, Unit> SaveActionConfigCommand { get; }

    /// <summary>Gets the command that appends <see cref="SelectedKeyToAdd"/> to <see cref="EditMapToKeyboardKeys"/>.</summary>
    public ReactiveCommand<Unit, Unit> AddKeyToMapToKeyboardCommand { get; }

    /// <summary>Gets the command that removes a key (chip) from <see cref="EditMapToKeyboardKeys"/>.</summary>
    public ReactiveCommand<string, Unit> RemoveKeyFromMapToKeyboardCommand { get; }

    // ─── Public Methods ─────────────────────────────────────────────────────────

    /// <summary>
    /// Saves the current edit-form values into the selected bound action.
    /// </summary>
    public void SaveCurrentActionConfig() => SaveActionConfig();

    /// <summary>
    /// Refreshes the device list from <see cref="IDeviceManager.Devices"/> and repopulates
    /// the action-type registry. Call after devices are initialized.
    /// </summary>
    public void RefreshDevices()
    {
        Dispatcher.UIThread.Post(() =>
        {
            Devices.Clear();
            foreach (var d in _deviceManager.Devices)
                Devices.Add(new DeviceViewModel(d));

            SelectedDevice = Devices.Count > 0 ? Devices[0] : null;
        });

        RefreshActionTypes();
    }

    // ─── Private Helpers ────────────────────────────────────────────────────────

    private void RefreshActionTypes()
    {
        AvailableActionTypes.Clear();
        foreach (var descriptor in _actionRegistry.GetAll())
            AvailableActionTypes.Add(descriptor);
        SelectedNewActionType = AvailableActionTypes.Count > 0 ? AvailableActionTypes[0] : null;
    }

    private void OnSelectedDeviceChanged(DeviceViewModel? device)
    {
        AvailableInputs.Clear();
        SelectedInput = null;
        if (device?.Device is null) return;

        for (var i = 1; i <= device.Device.AxisCount; i++)
            AvailableInputs.Add(new InputDescriptorViewModel(InputType.JoystickAxis, i));
        for (var i = 1; i <= device.Device.ButtonCount; i++)
            AvailableInputs.Add(new InputDescriptorViewModel(InputType.JoystickButton, i));
        for (var i = 1; i <= device.Device.HatCount; i++)
            AvailableInputs.Add(new InputDescriptorViewModel(InputType.JoystickHat, i));

        SelectedInput = AvailableInputs.Count > 0 ? AvailableInputs[0] : null;
    }

    private void RebuildBoundActions()
    {
        BoundActions.Clear();
        SelectedBoundAction = null;

        var profile = _profileState.CurrentProfile;
        if (profile is null || SelectedDevice is null || SelectedInput is null)
            return;

        var deviceGuid = SelectedDevice.Device.Guid;
        var inputType  = SelectedInput.InputType;
        var identifier = SelectedInput.Identifier;

        var binding = profile.Bindings.FirstOrDefault(b =>
            b.DeviceGuid == deviceGuid &&
            b.InputType  == inputType  &&
            b.Identifier == identifier);

        if (binding is not null)
        {
            foreach (var ba in binding.Actions)
                BoundActions.Add(new BoundActionViewModel(ba, _actionRegistry));
        }

        SelectedBoundAction = BoundActions.FirstOrDefault();
    }

    private void OnSelectedBoundActionChanged(BoundActionViewModel? vm)
    {
        this.RaisePropertyChanged(nameof(ShowVJoyAxisConfig));
        this.RaisePropertyChanged(nameof(ShowVJoyButtonConfig));
        this.RaisePropertyChanged(nameof(ShowVJoyHatConfig));
        this.RaisePropertyChanged(nameof(ShowMacroConfig));
        this.RaisePropertyChanged(nameof(ShowMapToKeyboardConfig));
        this.RaisePropertyChanged(nameof(ShowButtonsToHatConfig));
        this.RaisePropertyChanged(nameof(ShowButtonsToAxesConfig));
        this.RaisePropertyChanged(nameof(ShowHatToAxisConfig));
        this.RaisePropertyChanged(nameof(ShowMapToArrowKeysConfig));
        this.RaisePropertyChanged(nameof(ShowConfigPanel));

        if (vm is null) return;

        var cfg = vm.Model.Configuration;
        switch (vm.ActionTag)
        {
            case VJoyAxisDescriptor.ActionTag:
                EditVJoyDeviceId  = cfg?["vjoyId"]?.GetValue<int>() ?? 1;
                EditVJoyAxisIndex = cfg?["axisIndex"]?.GetValue<int>() ?? 1;
                break;
            case VJoyButtonDescriptor.ActionTag:
                EditVJoyDeviceId        = cfg?["vjoyId"]?.GetValue<int>() ?? 1;
                EditVJoyButtonIndex     = cfg?["buttonIndex"]?.GetValue<int>() ?? 1;
                EditVJoyButtonThreshold = cfg?["threshold"]?.GetValue<double>() ?? 0.5;
                break;
            case VJoyHatDescriptor.ActionTag:
                EditVJoyDeviceId = cfg?["vjoyId"]?.GetValue<int>() ?? 1;
                EditVJoyHatIndex = cfg?["hatIndex"]?.GetValue<int>() ?? 1;
                break;
            case ButtonsToHatDescriptor.ActionTag:
                EditVJoyDeviceId             = cfg?["vjoyId"]?.GetValue<int>() ?? 1;
                EditVJoyHatIndex             = cfg?["hatIndex"]?.GetValue<int>() ?? 1;
                EditDirectionalUpButtonId    = cfg?["upButtonId"]?.GetValue<int>() ?? 1;
                EditDirectionalDownButtonId  = cfg?["downButtonId"]?.GetValue<int>() ?? 2;
                EditDirectionalLeftButtonId  = cfg?["leftButtonId"]?.GetValue<int>() ?? 3;
                EditDirectionalRightButtonId = cfg?["rightButtonId"]?.GetValue<int>() ?? 4;
                break;
            case ButtonsToAxesDescriptor.ActionTag:
                EditVJoyDeviceId            = cfg?["vjoyId"]?.GetValue<int>() ?? 1;
                EditButtonsToAxesXAxisIndex = cfg?["xAxisIndex"]?.GetValue<int>() ?? 1;
                EditButtonsToAxesYAxisIndex = cfg?["yAxisIndex"]?.GetValue<int>() ?? 2;
                EditDirectionalUpButtonId   = cfg?["upButtonId"]?.GetValue<int>() ?? 1;
                EditDirectionalDownButtonId = cfg?["downButtonId"]?.GetValue<int>() ?? 2;
                EditDirectionalLeftButtonId = cfg?["leftButtonId"]?.GetValue<int>() ?? 3;
                EditDirectionalRightButtonId = cfg?["rightButtonId"]?.GetValue<int>() ?? 4;
                break;
            case MacroActionDescriptor.ActionTag:
                EditMacroKeys = cfg?["keys"]?.GetValue<string>() ?? string.Empty;
                break;
            case HatToAxisDescriptor.ActionTag:
                EditVJoyDeviceId       = cfg?["vjoyId"]?.GetValue<int>()     ?? 1;
                EditHatToAxisXAxisIndex = cfg?["xAxisIndex"]?.GetValue<int>() ?? 1;
                EditHatToAxisYAxisIndex = cfg?["yAxisIndex"]?.GetValue<int>() ?? 2;
                break;
            case MapToKeyboardActionDescriptor.ActionTag:
            {
                EditMapToKeyboardKeys = cfg?["keys"]?.GetValue<string>() ?? string.Empty;
                // Canonicalize to the enum name so picker matching (ordinal) agrees with
                // the functor's case-insensitive parse and its Hold fallback.
                var rawBehavior = cfg?["behavior"]?.GetValue<string>() ?? string.Empty;
                EditMapToKeyboardBehavior = Enum.TryParse<MapToKeyboardActionDescriptor.KeyBehavior>(
                        rawBehavior, ignoreCase: true, out var parsedBehavior)
                    ? parsedBehavior.ToString()
                    : nameof(MapToKeyboardActionDescriptor.KeyBehavior.Hold);
                break;
            }
            case MapToArrowKeysActionDescriptor.ActionTag:
                EditMapToArrowKeysUpKey    = cfg?["upKey"]?.GetValue<string>()    ?? "Up";
                EditMapToArrowKeysDownKey  = cfg?["downKey"]?.GetValue<string>()  ?? "Down";
                EditMapToArrowKeysLeftKey  = cfg?["leftKey"]?.GetValue<string>()  ?? "Left";
                EditMapToArrowKeysRightKey = cfg?["rightKey"]?.GetValue<string>() ?? "Right";
                break;
        }
    }

    private void AddAction()
    {
        if (SelectedNewActionType is null || SelectedInput is null) return;
        if (IsMultiButtonAction(SelectedNewActionType.Tag) && SelectedInput.InputType != InputType.JoystickButton)
        {
            _logger.LogWarning(
                "Cannot add action {ActionTag} to non-button input type {InputType}",
                SelectedNewActionType.Tag,
                SelectedInput.InputType);
            return;
        }
        if (IsHatOnlyAction(SelectedNewActionType.Tag) && SelectedInput.InputType != InputType.JoystickHat)
        {
            _logger.LogWarning(
                "Cannot add action {ActionTag} to non-hat input type {InputType}",
                SelectedNewActionType.Tag,
                SelectedInput.InputType);
            return;
        }

        var binding = FindOrCreateBinding(create: true);
        if (binding is null) return;

        var newAction = new BoundAction
        {
            ActionTag     = SelectedNewActionType.Tag,
            Configuration = BuildDefaultConfig(SelectedNewActionType.Tag),
        };
        binding.Actions.Add(newAction);

        var vm = new BoundActionViewModel(newAction, _actionRegistry);
        BoundActions.Add(vm);
        SelectedBoundAction = vm;
        SyncMultiButtonBindings(newAction);
        RebuildBoundActions();
        SelectedBoundAction = BoundActions.FirstOrDefault(bvm => ReferenceEquals(bvm.Model, newAction))
                           ?? BoundActions.FirstOrDefault(bvm => GetMappingId(bvm.Model.Configuration) == GetMappingId(newAction.Configuration))
                           ?? BoundActions.FirstOrDefault();
        _profileState.NotifyProfileModified();
    }

    private JsonObject? BuildDefaultConfig(string tag)
    {
        var selectedButtonId = SelectedInput?.Identifier ?? 1;

        return tag switch
        {
            VJoyAxisDescriptor.ActionTag   => new JsonObject { ["vjoyId"] = 1, ["axisIndex"]   = 1 },
            VJoyButtonDescriptor.ActionTag => new JsonObject { ["vjoyId"] = 1, ["buttonIndex"] = 1 },
            VJoyHatDescriptor.ActionTag    => new JsonObject { ["vjoyId"] = 1, ["hatIndex"]    = 1 },
            ButtonsToHatDescriptor.ActionTag => new JsonObject
            {
                ["mappingId"]    = Guid.NewGuid().ToString("N"),
                ["vjoyId"]       = 1,
                ["hatIndex"]     = 1,
                ["upButtonId"]   = selectedButtonId,
                ["downButtonId"] = selectedButtonId,
                ["leftButtonId"] = selectedButtonId,
                ["rightButtonId"]= selectedButtonId,
            },
            ButtonsToAxesDescriptor.ActionTag => new JsonObject
            {
                ["mappingId"]    = Guid.NewGuid().ToString("N"),
                ["vjoyId"]       = 1,
                ["xAxisIndex"]   = 1,
                ["yAxisIndex"]   = 2,
                ["upButtonId"]   = selectedButtonId,
                ["downButtonId"] = selectedButtonId,
                ["leftButtonId"] = selectedButtonId,
                ["rightButtonId"]= selectedButtonId,
            },
            MacroActionDescriptor.ActionTag         => new JsonObject { ["keys"] = string.Empty, ["onPress"] = true },
            MapToKeyboardActionDescriptor.ActionTag => new JsonObject { ["keys"] = string.Empty, ["behavior"] = "Hold" },
            MapToArrowKeysActionDescriptor.ActionTag => new JsonObject
            {
                ["upKey"]    = "Up",
                ["downKey"]  = "Down",
                ["leftKey"]  = "Left",
                ["rightKey"] = "Right",
            },
            HatToAxisDescriptor.ActionTag           => new JsonObject { ["vjoyId"] = 1, ["xAxisIndex"] = 1, ["yAxisIndex"] = 2 },
            _ => null,
        };
    }

    private void RemoveAction()
    {
        if (SelectedBoundAction is null) return;

        if (IsMultiButtonAction(SelectedBoundAction.ActionTag))
        {
            RemoveSynchronizedMultiButtonActions(SelectedBoundAction.Model);
            RebuildBoundActions();
            _profileState.NotifyProfileModified();
            return;
        }

        var binding = FindOrCreateBinding(create: false);
        if (binding is null) return;

        binding.Actions.Remove(SelectedBoundAction.Model);
        BoundActions.Remove(SelectedBoundAction);
        SelectedBoundAction = BoundActions.FirstOrDefault();
        _profileState.NotifyProfileModified();
    }

    private void MoveUp()
    {
        if (SelectedBoundAction is null) return;
        var idx = BoundActions.IndexOf(SelectedBoundAction);
        if (idx <= 0) return;

        var binding = FindOrCreateBinding(create: false);
        if (binding is null) return;

        BoundActions.Move(idx, idx - 1);
        var tmp = binding.Actions[idx];
        binding.Actions[idx] = binding.Actions[idx - 1];
        binding.Actions[idx - 1] = tmp;
        _profileState.NotifyProfileModified();
    }

    private void MoveDown()
    {
        if (SelectedBoundAction is null) return;
        var idx = BoundActions.IndexOf(SelectedBoundAction);
        if (idx < 0 || idx >= BoundActions.Count - 1) return;

        var binding = FindOrCreateBinding(create: false);
        if (binding is null) return;

        BoundActions.Move(idx, idx + 1);
        var tmp = binding.Actions[idx];
        binding.Actions[idx] = binding.Actions[idx + 1];
        binding.Actions[idx + 1] = tmp;
        _profileState.NotifyProfileModified();
    }

    private void SaveActionConfig()
    {
        if (SelectedBoundAction is null) return;

        var model = SelectedBoundAction.Model;
        model.Configuration = model.ActionTag switch
        {
            VJoyAxisDescriptor.ActionTag => new JsonObject
            {
                ["vjoyId"]    = EditVJoyDeviceId,
                ["axisIndex"] = EditVJoyAxisIndex,
            },
            VJoyButtonDescriptor.ActionTag => new JsonObject
            {
                ["vjoyId"]      = EditVJoyDeviceId,
                ["buttonIndex"] = EditVJoyButtonIndex,
                ["threshold"]   = EditVJoyButtonThreshold,
            },
            VJoyHatDescriptor.ActionTag => new JsonObject
            {
                ["vjoyId"]   = EditVJoyDeviceId,
                ["hatIndex"] = EditVJoyHatIndex,
            },
            ButtonsToHatDescriptor.ActionTag => new JsonObject
            {
                ["mappingId"]    = GetOrCreateMappingId(model.Configuration),
                ["vjoyId"]       = EditVJoyDeviceId,
                ["hatIndex"]     = EditVJoyHatIndex,
                ["upButtonId"]   = EditDirectionalUpButtonId,
                ["downButtonId"] = EditDirectionalDownButtonId,
                ["leftButtonId"] = EditDirectionalLeftButtonId,
                ["rightButtonId"]= EditDirectionalRightButtonId,
            },
            ButtonsToAxesDescriptor.ActionTag => new JsonObject
            {
                ["mappingId"]    = GetOrCreateMappingId(model.Configuration),
                ["vjoyId"]       = EditVJoyDeviceId,
                ["xAxisIndex"]   = EditButtonsToAxesXAxisIndex,
                ["yAxisIndex"]   = EditButtonsToAxesYAxisIndex,
                ["upButtonId"]   = EditDirectionalUpButtonId,
                ["downButtonId"] = EditDirectionalDownButtonId,
                ["leftButtonId"] = EditDirectionalLeftButtonId,
                ["rightButtonId"]= EditDirectionalRightButtonId,
            },
            MacroActionDescriptor.ActionTag => new JsonObject
            {
                ["keys"]    = EditMacroKeys,
                ["onPress"] = true,
            },
            MapToKeyboardActionDescriptor.ActionTag => new JsonObject
            {
                ["keys"]     = EditMapToKeyboardKeys,
                ["behavior"] = EditMapToKeyboardBehavior,
            },
            MapToArrowKeysActionDescriptor.ActionTag => new JsonObject
            {
                ["upKey"]    = EditMapToArrowKeysUpKey,
                ["downKey"]  = EditMapToArrowKeysDownKey,
                ["leftKey"]  = EditMapToArrowKeysLeftKey,
                ["rightKey"] = EditMapToArrowKeysRightKey,
            },
            HatToAxisDescriptor.ActionTag => new JsonObject
            {
                ["vjoyId"]     = EditVJoyDeviceId,
                ["xAxisIndex"] = EditHatToAxisXAxisIndex,
                ["yAxisIndex"] = EditHatToAxisYAxisIndex,
            },
            _ => model.Configuration,
        };

        SyncMultiButtonBindings(model);

        if (IsMultiButtonAction(model.ActionTag))
        {
            var mappingId = GetMappingId(model.Configuration);
            RebuildBoundActions();
            SelectedBoundAction = mappingId is null
                ? BoundActions.FirstOrDefault()
                : BoundActions.FirstOrDefault(vm =>
                    vm.ActionTag == model.ActionTag &&
                    GetMappingId(vm.Model.Configuration) == mappingId);
        }
        else
        {
            // Rebuild VM at current index to refresh summary.
            var idx = BoundActions.IndexOf(SelectedBoundAction);
            if (idx >= 0)
            {
                var refreshed = new BoundActionViewModel(model, _actionRegistry);
                BoundActions[idx] = refreshed;
                SelectedBoundAction = refreshed;
            }
        }

        _profileState.NotifyProfileModified();
        _logger.LogTrace("Action config saved for tag {Tag}", model.ActionTag);
    }

    private void SyncMultiButtonBindings(BoundAction model)
    {
        if (!IsMultiButtonAction(model.ActionTag)) return;

        var profile = _profileState.CurrentProfile;
        if (profile is null || SelectedDevice is null) return;

        var mappingId        = GetOrCreateMappingId(model.Configuration);
        var referencedButtonIds = GetReferencedButtonIds(model.Configuration);
        var deviceGuid       = SelectedDevice.Device.Guid;

        foreach (var binding in profile.Bindings
                     .Where(b => b.DeviceGuid == deviceGuid && b.InputType == InputType.JoystickButton))
        {
            var peerAction = binding.Actions.FirstOrDefault(a =>
                a.ActionTag == model.ActionTag &&
                GetMappingId(a.Configuration) == mappingId);

            if (peerAction is null) continue;

            if (!referencedButtonIds.Contains(binding.Identifier))
            {
                binding.Actions.Remove(peerAction);
                continue;
            }

            if (!ReferenceEquals(peerAction, model))
                peerAction.Configuration = (JsonObject?)model.Configuration?.DeepClone();
        }

        foreach (var buttonId in referencedButtonIds)
        {
            var binding = FindOrCreateButtonBinding(profile.Bindings, deviceGuid, buttonId, create: true);
            if (binding is null) continue;

            var peerAction = binding.Actions.FirstOrDefault(a =>
                a.ActionTag == model.ActionTag &&
                GetMappingId(a.Configuration) == mappingId);

            if (peerAction is null)
            {
                if (ReferenceEquals(model, binding.Actions.FirstOrDefault(a => ReferenceEquals(a, model))))
                    continue;

                binding.Actions.Add(new BoundAction
                {
                    ActionTag     = model.ActionTag,
                    Configuration = (JsonObject?)model.Configuration?.DeepClone(),
                });
            }
            else if (!ReferenceEquals(peerAction, model))
            {
                peerAction.Configuration = (JsonObject?)model.Configuration?.DeepClone();
            }
        }
    }

    private void RemoveSynchronizedMultiButtonActions(BoundAction model)
    {
        var profile = _profileState.CurrentProfile;
        if (profile is null || SelectedDevice is null)
        {
            RemoveCurrentActionOnly(model);
            return;
        }

        var mappingId = GetMappingId(model.Configuration);
        if (mappingId is null)
        {
            RemoveCurrentActionOnly(model);
            return;
        }

        var deviceGuid = SelectedDevice.Device.Guid;
        foreach (var binding in profile.Bindings
                     .Where(b => b.DeviceGuid == deviceGuid && b.InputType == InputType.JoystickButton))
        {
            binding.Actions.RemoveAll(action =>
                action.ActionTag == model.ActionTag &&
                GetMappingId(action.Configuration) == mappingId);
        }
    }

    private void RemoveCurrentActionOnly(BoundAction model)
    {
        var binding = FindOrCreateBinding(create: false);
        binding?.Actions.Remove(model);
    }

    private static bool IsMultiButtonAction(string actionTag) =>
        actionTag is ButtonsToHatDescriptor.ActionTag or ButtonsToAxesDescriptor.ActionTag;

    private static bool IsHatOnlyAction(string actionTag) =>
        actionTag is HatToAxisDescriptor.ActionTag or MapToArrowKeysActionDescriptor.ActionTag;

    private static string GetOrCreateMappingId(JsonObject? configuration)
    {
        if (configuration?["mappingId"]?.GetValue<string>() is { Length: > 0 } mappingId)
            return mappingId;

        mappingId = Guid.NewGuid().ToString("N");
        if (configuration is not null)
            configuration["mappingId"] = mappingId;
        return mappingId;
    }

    private static string? GetMappingId(JsonObject? configuration) =>
        configuration?["mappingId"]?.GetValue<string>();

    private static HashSet<int> GetReferencedButtonIds(JsonObject? configuration)
    {
        HashSet<int> buttonIds = [];

        AddIfPositive(buttonIds, configuration?["upButtonId"]?.GetValue<int>() ?? 0);
        AddIfPositive(buttonIds, configuration?["downButtonId"]?.GetValue<int>() ?? 0);
        AddIfPositive(buttonIds, configuration?["leftButtonId"]?.GetValue<int>() ?? 0);
        AddIfPositive(buttonIds, configuration?["rightButtonId"]?.GetValue<int>() ?? 0);

        return buttonIds;
    }

    private static void AddIfPositive(ISet<int> target, int value)
    {
        if (value > 0)
            target.Add(value);
    }

    private static InputBinding? FindOrCreateButtonBinding(List<InputBinding> bindings, Guid deviceGuid, int buttonId, bool create)
    {
        var binding = bindings.FirstOrDefault(
            b => b.DeviceGuid == deviceGuid &&
                 b.InputType  == InputType.JoystickButton &&
                 b.Identifier == buttonId);

        if (binding is null && create)
        {
            binding = new InputBinding
            {
                DeviceGuid = deviceGuid,
                InputType  = InputType.JoystickButton,
                Identifier = buttonId,
            };
            bindings.Add(binding);
        }

        return binding;
    }

    /// <summary>
    /// Finds the <see cref="InputBinding"/> for the selected device+input in the current profile.
    /// If <paramref name="create"/> is true, creates the binding when absent.
    /// </summary>
    private InputBinding? FindOrCreateBinding(bool create)
    {
        var profile = _profileState.CurrentProfile;
        if (profile is null || SelectedDevice is null || SelectedInput is null)
            return null;

        var deviceGuid = SelectedDevice.Device.Guid;
        var inputType  = SelectedInput.InputType;
        var identifier = SelectedInput.Identifier;

        var binding = profile.Bindings.FirstOrDefault(
            b => b.DeviceGuid == deviceGuid &&
                 b.InputType  == inputType  &&
                 b.Identifier == identifier);

        if (binding is null && create)
        {
            binding = new InputBinding
            {
                DeviceGuid = deviceGuid,
                InputType  = inputType,
                Identifier = identifier,
            };
            profile.Bindings.Add(binding);
        }

        return binding;
    }

    private void OnProfileChanged(object? sender, Profile? profile)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _hasProfileSubject.OnNext(_profileState.CurrentProfile is not null);
            this.RaisePropertyChanged(nameof(HasProfile));
            RebuildBoundActions();
        });
    }

    // ─── Map-to-Keyboard key picker helpers ─────────────────────────────────────

    private static string[] ParseKeyList(string raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void SyncKeyChipsFromString()
    {
        if (_syncingKeyChips) return;

        _syncingKeyChips = true;
        try
        {
            MapToKeyboardKeyChips.Clear();
            foreach (var key in ParseKeyList(_editMapToKeyboardKeys))
                MapToKeyboardKeyChips.Add(key);
        }
        finally
        {
            _syncingKeyChips = false;
        }
    }

    private void AddSelectedKeyToMapToKeyboard()
    {
        var key = SelectedKeyToAdd?.Trim();
        if (string.IsNullOrEmpty(key)) return;

        if (!IsRecognizedKeyName(key))
        {
            AddKeyErrorMessage = $"Unrecognized key: \"{key}\"";
            return;
        }

        // Key names are saved as one comma-separated string, so a literal "," would be read
        // back as an empty entry and lost. Store the Oem name of the same physical key instead.
        if (key == ",")
        {
            key = "OemComma";
        }

        var current = ParseKeyList(_editMapToKeyboardKeys).ToList();
        if (current.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)))
            return;

        current.Add(key);
        EditMapToKeyboardKeys = string.Join(",", current);
        SelectedKeyToAdd = null;
    }

    /// <summary>
    /// Returns whether <paramref name="keyName"/> is a name the active keyboard
    /// simulator understands, per <see cref="AvailableKeyNames"/>.
    /// </summary>
    private bool IsRecognizedKeyName(string keyName) =>
        AvailableKeyNames.Contains(keyName, StringComparer.OrdinalIgnoreCase);

    private void RemoveKeyFromMapToKeyboard(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;

        var current = ParseKeyList(_editMapToKeyboardKeys)
            .Where(k => !string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            .ToList();

        EditMapToKeyboardKeys = string.Join(",", current);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _profileState.ProfileChanged -= OnProfileChanged;
        _hasProfileSubject.Dispose();
        _editMapToKeyboardBehaviorDescription.Dispose();
        _isMapToArrowKeysUpKeyUnrecognized.Dispose();
        _isMapToArrowKeysDownKeyUnrecognized.Dispose();
        _isMapToArrowKeysLeftKeyUnrecognized.Dispose();
        _isMapToArrowKeysRightKeyUnrecognized.Dispose();
    }
}
