namespace Udir.Chatbot.Api;

public static class AuthConfigurationGuard
{
    public static void Validate(bool authDisabled, string environmentName)
    {
        if (authDisabled && !string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Auth:Disabled can only be enabled in the Development environment.");
    }
}
