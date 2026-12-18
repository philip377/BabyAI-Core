namespace BabyAI.Desktop;

// Only confirmed facts can leave the isolated reader. No message, path or
// exception object from an authority, worker or driver crosses this boundary.
internal enum GingerReadFailure
{
    Unknown = 0,
    AddressSpace,
    MetricsUnavailable,
    ProcessChanged,
    PermissionRevoked,
    AccessibilityRpc
}

internal static class GingerReadFailures
{
    internal static InvalidDataException Rejected(GingerReadFailure reason)
    {
        string message = reason switch
        {
            GingerReadFailure.AddressSpace =>
                "Чтение остановлено. 32-разрядный Ginger достиг предела безопасного использования адресного пространства.",
            GingerReadFailure.MetricsUnavailable =>
                "Чтение остановлено. Не удалось проверить запас адресного пространства 32-разрядного Ginger.",
            GingerReadFailure.ProcessChanged =>
                "Чтение остановлено. Процесс Ginger сменился.",
            GingerReadFailure.PermissionRevoked =>
                "Чтение остановлено. Разрешение на чтение Ginger отозвано.",
            GingerReadFailure.AccessibilityRpc =>
                "Чтение остановлено. Windows вернула ошибку 0x80010100 при обращении к интерфейсу Ginger.",
            _ => "Проверка начального снимка Ginger прервана."
        };
        var failure = new InvalidDataException(message);
        if (reason != GingerReadFailure.Unknown && Enum.IsDefined(reason))
            failure.Data[nameof(GingerReadFailure)] = reason;
        return failure;
    }
}
