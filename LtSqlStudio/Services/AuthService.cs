using System.Net.Mail;
using System.Text.RegularExpressions;
using LtSqlStudio.Models;

namespace LtSqlStudio.Services;

/// <summary>
/// Registracija, prisijungimas ir slaptažodžio keitimas su visomis tikrinimo taisyklėmis.
/// Tos pačios taisyklės pakartotos ir naršyklėje (wwwroot/js/rules.js), kad vartotojas klaidas matytų rašydamas,
/// bet galutinė patikra visada atliekama čia, serveryje.
/// </summary>
public sealed class AuthService
{
    public const int UsernameMin = 3;
    public const int UsernameMax = 24;
    public const int EmailMax = 190;
    public const int PasswordMin = 8;
    public const int PasswordMax = 128;

    // Prasideda raide; toliau raidės, skaičiai, taškas, pabraukimas, brūkšnelis (iš viso 3–24 simboliai).
    private static readonly Regex UsernameRx = new(@"^[A-Za-z][A-Za-z0-9_.\-]{2,23}\z", RegexOptions.Compiled);
    private static readonly Regex EmailRx = new(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}\z", RegexOptions.Compiled);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "administrator", "administratorius", "root", "system", "support", "moderator", "ltsql"
    };

    private static readonly HashSet<string> CommonPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "password123", "passw0rd", "12345678", "123456789", "1234567890",
        "qwerty123", "qwertyuiop", "iloveyou", "admin123", "letmein123", "welcome123",
        "slaptazodis", "slaptazodis1", "slaptazodis123", "labas123", "labaslabas", "lietuva123",
        "abcd1234", "abc12345", "11111111", "00000000"
    };

    private static readonly object RegisterLock = new();

    private readonly UserStore _users;
    private readonly PasswordHasher _hasher;
    private readonly LoginThrottle _throttle;

    // Naudojama, kai tokio vartotojo nėra: slaptažodį vis tiek tikriname, kad atsakymo laikas neišduotų,
    // ar vartotojo vardas egzistuoja.
    private readonly Lazy<string> _dummyHash;

    public AuthService(UserStore users, PasswordHasher hasher, LoginThrottle throttle)
    {
        _users = users;
        _hasher = hasher;
        _throttle = throttle;
        _dummyHash = new Lazy<string>(() => _hasher.Hash("not-a-real-password-Aa1"));
    }

    // =====================================================================
    //  Registracija
    // =====================================================================

    public UserRecord Register(RegisterRequest request)
    {
        var username = (request.Username ?? "").Trim();
        var email = (request.Email ?? "").Trim().ToLowerInvariant();
        var password = request.Password ?? "";
        var firstUser = _users.Count() == 0;

        var errors = new Dictionary<string, string>();

        var usernameError = ValidateUsername(username, allowReserved: firstUser);
        if (usernameError is not null)
            errors["username"] = usernameError;

        var emailError = ValidateEmail(email);
        if (emailError is not null)
            errors["email"] = emailError;

        var passwordError = ValidatePassword(password, username, email);
        if (passwordError is not null)
            errors["password"] = passwordError;

        if (passwordError is null && password != (request.ConfirmPassword ?? ""))
            errors["confirmPassword"] = "Slaptažodžiai nesutampa.";

        if (!request.AcceptTerms)
            errors["acceptTerms"] = "Norėdami tęsti, pažymėkite, kad susipažinote.";

        if (errors.Count > 0)
            throw new ValidationException(errors);

        var hash = _hasher.Hash(password);

        // Užraktas, kad du vienu metu registruojami pirmieji vartotojai neįgytų abu administratoriaus rolės.
        lock (RegisterLock)
        {
            if (_users.UsernameTaken(username))
                errors["username"] = "Šis vartotojo vardas jau užimtas.";
            if (_users.EmailTaken(email))
                errors["email"] = "Šis el. paštas jau užregistruotas.";
            if (errors.Count > 0)
                throw new ValidationException(errors);

            // Pirmas užsiregistravęs vartotojas tampa administratoriumi.
            var role = _users.Count() == 0 ? UserRecord.AdminRole : UserRecord.UserRole;
            var id = _users.Create(username, email, hash, role);
            _users.MarkLogin(id);
            return _users.FindById(id) ?? throw new UserFacingException("Nepavyko sukurti paskyros.", 500);
        }
    }

    // =====================================================================
    //  Prisijungimas
    // =====================================================================

    public UserRecord Login(LoginRequest request, string clientIp)
    {
        var identifier = (request.Identifier ?? "").Trim();
        var password = request.Password ?? "";

        var errors = new Dictionary<string, string>();
        if (identifier.Length == 0)
            errors["identifier"] = "Įveskite vartotojo vardą arba el. paštą.";
        if (password.Length == 0)
            errors["password"] = "Įveskite slaptažodį.";
        if (errors.Count > 0)
            throw new ValidationException(errors);

        if (identifier.Length > EmailMax || password.Length > PasswordMax)
            throw new UserFacingException("Neteisingas vartotojo vardas, el. paštas arba slaptažodis.", 401);

        var key = identifier.ToLowerInvariant() + "|" + clientIp;
        if (_throttle.IsLocked(key, out var remaining))
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
            throw new UserFacingException(
                $"Per daug nesėkmingų bandymų. Bandykite dar kartą po {minutes} min.", 429);
        }

        var user = _users.FindByLogin(identifier);
        var passwordOk = _hasher.Verify(password, user?.PasswordHash ?? _dummyHash.Value);

        if (user is null || !passwordOk)
        {
            _throttle.Fail(key);
            throw new UserFacingException("Neteisingas vartotojo vardas, el. paštas arba slaptažodis.", 401);
        }

        if (!user.IsActive)
            throw new UserFacingException("Ši paskyra išjungta. Kreipkitės į administratorių.", 403);

        _throttle.Reset(key);
        _users.MarkLogin(user.Id);
        return _users.FindById(user.Id) ?? user;
    }

    // =====================================================================
    //  Slaptažodžio keitimas
    // =====================================================================

    public void ChangePassword(UserRecord user, ChangePasswordRequest request)
    {
        var current = request.CurrentPassword ?? "";
        var next = request.NewPassword ?? "";
        var errors = new Dictionary<string, string>();

        if (current.Length == 0)
            errors["currentPassword"] = "Įveskite dabartinį slaptažodį.";
        else if (current.Length > PasswordMax || !_hasher.Verify(current, user.PasswordHash))
            errors["currentPassword"] = "Dabartinis slaptažodis neteisingas.";

        var error = ValidatePassword(next, user.Username, user.Email);
        if (error is not null)
            errors["newPassword"] = error;
        else if (next == current)
            errors["newPassword"] = "Naujas slaptažodis turi skirtis nuo dabartinio.";
        else if (next != (request.ConfirmPassword ?? ""))
            errors["confirmPassword"] = "Slaptažodžiai nesutampa.";

        if (errors.Count > 0)
            throw new ValidationException(errors);

        _users.SetPassword(user.Id, _hasher.Hash(next));
    }

    /// <summary>Administratorius nustato kito vartotojo slaptažodį.</summary>
    public void SetPasswordByAdmin(UserRecord target, string? newPassword)
    {
        var error = ValidatePassword(newPassword ?? "", target.Username, target.Email);
        if (error is not null)
            throw new ValidationException(new Dictionary<string, string> { ["newPassword"] = error });

        _users.SetPassword(target.Id, _hasher.Hash(newPassword!));
    }

    // =====================================================================
    //  Laukų taisyklės (kartojamos wwwroot/js/rules.js)
    // =====================================================================

    public static string? ValidateUsername(string username, bool allowReserved = false)
    {
        if (username.Length == 0)
            return "Įveskite vartotojo vardą.";
        if (username.Length < UsernameMin)
            return $"Vartotojo vardas turi būti bent {UsernameMin} simbolių.";
        if (username.Length > UsernameMax)
            return $"Vartotojo vardas gali būti ne ilgesnis nei {UsernameMax} simboliai.";
        if (!UsernameRx.IsMatch(username))
            return "Pradėkite raide; leidžiamos lotyniškos raidės, skaičiai, taškas, brūkšnelis ir pabraukimas.";
        if (!allowReserved && ReservedNames.Contains(username))
            return "Šis vartotojo vardas rezervuotas.";
        return null;
    }

    public static string? ValidateEmail(string email)
    {
        if (email.Length == 0)
            return "Įveskite el. paštą.";
        if (email.Length > EmailMax)
            return $"El. paštas per ilgas (daugiausia {EmailMax} simbolių).";
        if (!EmailRx.IsMatch(email))
            return "Įveskite teisingą el. pašto adresą, pvz., vardas@pastas.lt.";

        try
        {
            if (!string.Equals(new MailAddress(email).Address, email, StringComparison.OrdinalIgnoreCase))
                return "Įveskite teisingą el. pašto adresą, pvz., vardas@pastas.lt.";
        }
        catch (FormatException)
        {
            return "Įveskite teisingą el. pašto adresą, pvz., vardas@pastas.lt.";
        }

        return null;
    }

    public static string? ValidatePassword(string password, string username, string email)
    {
        if (password.Length == 0)
            return "Įveskite slaptažodį.";
        if (password.Length < PasswordMin)
            return $"Slaptažodis turi būti bent {PasswordMin} simbolių.";
        if (password.Length > PasswordMax)
            return $"Slaptažodis per ilgas (daugiausia {PasswordMax} simbolių).";
        if (!password.Any(char.IsLower))
            return "Slaptažodyje turi būti bent viena mažoji raidė.";
        if (!password.Any(char.IsUpper))
            return "Slaptažodyje turi būti bent viena didžioji raidė.";
        if (!password.Any(char.IsDigit))
            return "Slaptažodyje turi būti bent vienas skaičius.";

        if (username.Length >= UsernameMin && password.Contains(username, StringComparison.OrdinalIgnoreCase))
            return "Slaptažodyje neturi būti jūsų vartotojo vardo.";

        var emailName = email.Contains('@') ? email[..email.IndexOf('@')] : "";
        if (emailName.Length >= 4 && password.Contains(emailName, StringComparison.OrdinalIgnoreCase))
            return "Slaptažodyje neturi būti jūsų el. pašto pradžios.";

        if (CommonPasswords.Contains(password))
            return "Šis slaptažodis per paprastas ir dažnai naudojamas. Pasirinkite sudėtingesnį.";

        return null;
    }
}
