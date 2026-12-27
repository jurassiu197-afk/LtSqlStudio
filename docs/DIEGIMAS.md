# Diegimas ir nustatymai

## Reikalavimai

| Kas | Kam | Pastaba |
|---|---|---|
| .NET 10 SDK | programos paleidimas | `dotnet --version` turi rodyti 10.x |
| MySQL 8 arba MariaDB 10.4+ | duomenims | paprasčiausia – XAMPP (jame yra MariaDB ir phpMyAdmin) |
| Gemini API raktas | komandų atpažinimui | nemokamas: https://aistudio.google.com/apikey |
| Chrome, Edge arba Safari | balso valdymui | Firefox balso atpažinimo neturi, bet komandas galima rašyti |

## 1. Duomenų bazės paruošimas

1. Paleiskite MySQL (XAMPP → **MySQL → Start**).
2. Atidarykite phpMyAdmin (`http://localhost/phpmyadmin`) → skiltis **SQL**.
3. Įklijuokite visą [`LtSqlStudio/Database/setup.sql`](../LtSqlStudio/Database/setup.sql) ir paspauskite **Vykdyti**.
   Skriptą saugu paleisti pakartotinai. Jis sukuria:
   - bazę `ltsqlstudio` (vartotojai, užklausų žurnalas);
   - paskyrą `ltsql` (kuria bazes ir keičia duomenis, tik bazėse, kurių vardas prasideda `ltsql_`);
   - paskyrą `ltsql_ro` (tik `SELECT`; ja vykdomos laisvų klausimų užklausos).

Jei MySQL veikia ne `127.0.0.1:3306` arba pakeitėte slaptažodžius, atitinkamai pakeiskite
`LtSqlStudio/appsettings.json` skiltį `MySql`.

## 2. Gemini rakto nustatymas

Raktas niekada nerašomas į `appsettings.json`, nes tas failas patenka į GitHub. Pasirinkite vieną būdą:

**a) User Secrets (rekomenduojama).** Komandų eilutėje:
```
cd LtSqlStudio
dotnet user-secrets set "Gemini:ApiKey" "JŪSŲ_RAKTAS"
```
Visual Studio: dešinysis pelės klavišas ant projekto → **Manage User Secrets** ir įrašykite:
```json
{ "Gemini": { "ApiKey": "JŪSŲ_RAKTAS" } }
```

**b) Aplinkos kintamasis** `GEMINI_API_KEY` (Windows: `setx GEMINI_API_KEY "JŪSŲ_RAKTAS"`, tada iš naujo atidarykite terminalą).

**c) `appsettings.Development.json`** šalia `appsettings.json` (jis jau įrašytas į `.gitignore`):
```json
{ "Gemini": { "ApiKey": "JŪSŲ_RAKTAS" } }
```

Kitas modelis: `Gemini:Model` (numatytasis `gemini-3.1-flash-lite`). Vietoj Gemini galima naudoti Claude:
`Ai:Provider` = `Claude` ir raktas `Anthropic:ApiKey`.

## 3. Paleidimas

- **Visual Studio 2022/2026**: atidarykite `LtSqlStudio.sln` ir spauskite **F5**.
- **Komandų eilutė**: `dotnet run --project LtSqlStudio`.
- **Windows**: dukart spustelėkite `paleisti.bat` (jis ir atidaro naršyklę).

Atsidarykite `http://localhost:5080`. Pirmasis užsiregistravęs vartotojas tampa administratoriumi.
Prie administratoriaus puslapio (`Administravimas`) prisijungti galima tik šia paskyra.

## Naudingi nustatymai (`appsettings.json`)

| Nustatymas | Numatyta | Ką keičia |
|---|---|---|
| `Limits:MaxDatabasesPerUser` | 10 | kiek duomenų bazių gali turėti vienas vartotojas |
| `Limits:AskPerMinute` | 10 | kiek komandų / klausimų per minutę gali siųsti vienas vartotojas |
| `Ai:SampleRows` | 3 | kiek pavyzdinių eilučių siųsti modeliui (0 = tik schemą) |
| `Ai:FreeQuery` | true | ar komandų juostoje leisti laisvus klausimus (tik skaitymo užklausos) |
| `Ai:SelfRepair` | true | ar klausimų režime leisti modeliui vieną kartą pataisyti nepavykusią užklausą |

## Dažnos klaidos

| Pranešimas arba požymis | Ką daryti |
|---|---|
| „Nepavyko prisijungti prie MySQL serverio“ | XAMPP valdymo skydelyje prie MySQL paspauskite Start; patikrinkite `MySql` skiltį |
| „Access denied for user 'ltsql'“ | Dar nepaleistas `setup.sql` arba pakeisti slaptažodžiai tik viename iš failų |
| „Nenustatytas Gemini API raktas“ | Žr. 2 skyrių; po rakto įrašymo programą paleiskite iš naujo |
| „Per daug klausimų per trumpą laiką“ | Palaukite nurodytą laiką (riba `Limits:AskPerMinute`); nemokamas Gemini planas taip pat riboja užklausų kiekį |
| Mikrofonas neveikia | Naršyklėje leiskite mikrofoną (spynelė adreso juostoje); reikia interneto; naudokite Chrome / Edge |
| Prievadas 5080 užimtas | `appsettings.json` laukelyje `Urls` nurodykite kitą prievadą |
| „Gemini atmetė prieigą (403)“ | Raktas neteisingas ar atšauktas, arba nemokamas planas tam projektui nepasiekiamas; sukurkite naują raktą |
