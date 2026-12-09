namespace BenQPower
{
    /// <summary>
    /// RSA public key used to verify update manifests (update.json.sig).
    ///
    /// The key is compiled into the executable on purpose: a key in
    /// config.json could be swapped by anyone who can edit that file.
    ///
    /// Leave empty to disable self-update. To enable it:
    ///   1. BenQPower.exe --keygen C:\BenQPowerKeys
    ///      (keep benqpower-private.xml OFFLINE and out of the repository)
    ///   2. Paste the contents of benqpower-public.xml below and rebuild.
    /// See README, section "Self-update".
    /// </summary>
    internal static class UpdateKey
    {
        public const string PublicKeyXml = "";
    }
}
