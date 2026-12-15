namespace CWCopilot.Storage.Updates;

public static class ReleaseTrust
{
    // Публичный ключ выпуска. Закрытый ключ существует только в игнорируемом локальном хранилище автора.
    public static byte[] PublicKey => Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEn+OILgvn9TQMV9GkxPMSHdjEV3XX4NItkJh57SY4Su5Fw/FwTsk7OXN4OMNumdqenPVcTg4sjp4quB06EMXZCA==");
}
