namespace LtSqlStudio.Services;

/// <summary>
/// Kieno vardu vykdoma užklausa. ActorId – prisijungęs vartotojas. OwnerId – kieno duomenų bazėmis dirbama:
/// paprastam vartotojui tai visada jis pats, o administratorius, pridėjęs prie adreso „?as=vartotojo_id“,
/// gali dirbti su kito vartotojo bazėmis (administravimo puslapis, mygtukas „Atidaryti kaip vartotoją“).
/// </summary>
public sealed record RequestScope(long ActorId, string ActorName, bool IsAdmin, long OwnerId)
{
    public bool IsActingForOther => OwnerId != ActorId;
}

public static class RequestScopeExtensions
{
    public static RequestScope Scope(this HttpContext http) =>
        http.Items[typeof(RequestScope)] as RequestScope
        ?? throw new UserFacingException("Reikia prisijungti.", 401);
}
