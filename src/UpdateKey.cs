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
        public const string PublicKeyXml = "<RSAKeyValue><Modulus>uP2YyGEfASuNXS/ZtmoimAQLqTYjypFWV9GBKXUi7T5ReJ3R3Q2n5Qs8iFzVHNjjDm1hbExLpcwu9GtwylKAhyN6CRoFwA/QrW8QY4lvxOD6MN01EXDh19AkdYOLzP49KxH54/ysk2JckO2vVOV9w2vjnmdE5U80bhNI3rdjhzjDcdY+ESrPWCRifZehOLl0iAOqSGwhWdvdRFuGrfBBGo//DxZCeJ5BN3IuHyY8PxMHCpGZVF5bfnCIIU/TCT5FxYF6Vw2VfHsj3YANZ/IeHjzXkggZZuTMS0SJggjbc5Li6woSepVbqK+02mj4O4VnZQ3AK7mKXf/HsBU5etu1tbPA5+FHXPKBYtxer3n+2mPwwug/MxzgkLsarnhvDr4MD+iaE4DC6BMiGtzwS0A2lZg/EFH6x62gCIpVZLQLoI0wEBQerurS0rFXDqpNXlcQvdToW4CjQyuVud4yHulii6TPdZoWiOvTEDtEWZBE0HYqm5DjyzBNtSysQ/DxtijF</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    }
}
