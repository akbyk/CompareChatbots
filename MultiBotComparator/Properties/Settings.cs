using System.Configuration;

namespace MultiBotComparator.Properties;

/// <summary>
/// Hand-written equivalent of the designer-generated Settings class.
/// Values are persisted per-user (user.config under %LOCALAPPDATA%), never in source control.
/// </summary>
internal sealed class Settings : ApplicationSettingsBase
{
    public static Settings Default { get; } = (Settings)Synchronized(new Settings());

    /// <summary>DPAPI-protected (CurrentUser) OpenRouter API key, Base64 encoded.</summary>
    [UserScopedSetting]
    [DefaultSettingValue("")]
    public string EncryptedApiKey
    {
        get => (string)this[nameof(EncryptedApiKey)];
        set => this[nameof(EncryptedApiKey)] = value;
    }

    [UserScopedSetting]
    [DefaultSettingValue("")]
    public string SystemPrompt
    {
        get => (string)this[nameof(SystemPrompt)];
        set => this[nameof(SystemPrompt)] = value;
    }

    [UserScopedSetting]
    [DefaultSettingValue("0.7")]
    public double Temperature
    {
        get => (double)this[nameof(Temperature)];
        set => this[nameof(Temperature)] = value;
    }

    [UserScopedSetting]
    [DefaultSettingValue("True")]
    public bool DarkMode
    {
        get => (bool)this[nameof(DarkMode)];
        set => this[nameof(DarkMode)] = value;
    }

    [UserScopedSetting]
    [DefaultSettingValue("True")]
    public bool KeepHistoryOnModelSwitch
    {
        get => (bool)this[nameof(KeepHistoryOnModelSwitch)];
        set => this[nameof(KeepHistoryOnModelSwitch)] = value;
    }
}
