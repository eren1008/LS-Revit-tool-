namespace MepAutoBim.Core.Licensing
{
    public static class LicenseConfig
    {
        public const string ProductName = "MEP AUTO BIM for Revit (2020-2027)";
        public const string CurrentVersion = "1.4.0";
        public const string KeyPrefixV2 = "MEPRVT2-";

        // يُملأ تلقائياً أثناء البناء على GitHub Actions من المستودع و GitHub Secrets
        public const string UpdateManifestUrl = "";
        public const string NotificationWebhookUrl = "";

        public const string PreparedByCredit = "Prepared by eng.ahmed reda";
        public const string DeveloperTitle = "Senior Mechanical Engineer — MEP & Fire/Life Safety";
        public const string OwnerEmail = "ahmed6389034@gmail.com";
        public const string OwnerWhatsAppDigits = "966567161956";
        public const string OwnerPhoneDisplay = "+966567161956";
        public const int DefaultTrialDays = 7;

        // المفتاح العام RSA-2048 فقط (آمن تماماً للرفع على GitHub)
        public const string PublicKeyModulusB64 = "0Cm/8SAxfZOxh3e3eS9DZd2vOfH0xO1ew5EcN345AGN96GWEWr9T+6MkGoUE6pO+YP0MOLWPQARAYzrFtjk8mhXvtXtbTHD9i3MDrCYo/FrfFEEHrYi4QmrNh4AZb6te6JSnap26V6gSK4twuVWmQc1gibeVnlHf9U0nTd04/vJyEukzwmLuMEWvy73hkrhGQnlL+8seMc/kvVrnwnLJomyNSg2cqcxxkOaewm/Ac2f6n8bUopgW4gIIpe3AZis/WvECpxRCeaVvcVy6LNzU91XbadGmZomWzIGK+r7JKghx0tU7jjguLN1ZJTBXnvWBK4Ofs8eYML6yoTw3hGYC9Q==";
        public const string PublicKeyExponentB64 = "AQAB";
    }
}
