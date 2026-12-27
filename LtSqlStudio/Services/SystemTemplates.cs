using System.Globalization;
using System.Text.Json;
using LtSqlStudio.Models;

namespace LtSqlStudio.Services;

/// <summary>Sistemos lentelė: stulpeliai ir (neprivalomos) pavyzdinės eilutės. Stulpelis „id“ kuriamas automatiškai.</summary>
public sealed record SystemTable(string Name, List<ColumnDefinition> Columns, List<List<string?>>? Rows);

/// <summary>Informacinė sistema: duomenų bazė su keliomis susijusiomis lentelėmis.</summary>
public sealed record SystemSpec(string Name, string? Title, string? Description, List<SystemTable> Tables);

/// <summary>Sistemos kūrimo užklausa: arba šablono raktas, arba lentelių aprašas.</summary>
public sealed record SystemRequest(string? Name, string? Template, List<SystemTable>? Tables);

public sealed record TemplateInfo(string Key, string Title, string Description, string DefaultName, List<TemplateTableInfo> Tables);

public sealed record TemplateTableInfo(string Name, List<string> Columns, int Rows);

/// <summary>
/// Paruošti informacinių sistemų šablonai. Kiekvienas šablonas – kelios susijusios lentelės su pavyzdiniais
/// (išgalvotais) duomenimis, kad komandas galima būtų išbandyti iš karto.
/// </summary>
public static class SystemTemplates
{
    private static ColumnDefinition C(string name, string type) => new(name, type);

    private static List<string?> R(params string?[] values) => values.ToList();

    public static readonly IReadOnlyList<(string Key, SystemSpec Spec)> All = Build();

    public static SystemSpec? Find(string? key) =>
        All.FirstOrDefault(t => string.Equals(t.Key, (key ?? "").Trim(), StringComparison.OrdinalIgnoreCase)).Spec;

    public static string Keys => string.Join(", ", All.Select(t => t.Key));

    public static List<TemplateInfo> Describe() =>
        All.Select(t => new TemplateInfo(
            t.Key, t.Spec.Title ?? t.Key, t.Spec.Description ?? "", t.Spec.Name,
            t.Spec.Tables.Select(tb => new TemplateTableInfo(
                tb.Name, tb.Columns.Select(c => c.Name).ToList(), tb.Rows?.Count ?? 0)).ToList())).ToList();

    private static List<(string, SystemSpec)> Build() => new()
    {
        ("klientai_uzsakymai", new SystemSpec("klientai_uzsakymai", "Klientai ir užsakymai",
            "Parduotuvės ar paslaugų įmonės klientų sąrašas ir jų užsakymai.",
            new List<SystemTable>
            {
                new("klientai",
                    new() { C("vardas", "TEXT"), C("pavarde", "TEXT"), C("miestas", "TEXT"), C("el_pastas", "TEXT"), C("registracijos_data", "DATE") },
                    new()
                    {
                        R("Jonas", "Petraitis", "Kaunas", "jonas.petraitis@example.lt", "2026-01-14"),
                        R("Ona", "Kazlauskienė", "Vilnius", "ona.kazlauskiene@example.lt", "2026-02-02"),
                        R("Tomas", "Šimkus", "Klaipėda", "tomas.simkus@example.lt", "2026-03-21"),
                        R("Rūta", "Žukauskaitė", "Kaunas", "ruta.zukauskaite@example.lt", "2026-04-09"),
                        R("Andrius", "Jankauskas", "Šiauliai", "andrius.jankauskas@example.lt", "2026-05-17"),
                        R("Gintarė", "Stankevičiūtė", "Panevėžys", "gintare.stankeviciute@example.lt", "2026-06-03"),
                        R("Mantas", "Vasiliauskas", "Vilnius", "mantas.vasiliauskas@example.lt", "2026-07-25"),
                        R("Lina", "Kavaliauskaitė", "Kaunas", "lina.kavaliauskaite@example.lt", "2026-08-11")
                    }),
                new("uzsakymai",
                    new() { C("klientas_id", "INTEGER"), C("produktas", "TEXT"), C("kaina", "REAL"), C("uzsakymo_data", "DATE"), C("apmoketas", "BOOLEAN") },
                    new()
                    {
                        R("1", "Nešiojamas kompiuteris", "899.99", "2026-05-05", "taip"),
                        R("1", "Pelė", "19.50", "2026-06-12", "taip"),
                        R("2", "Monitorius", "229.00", "2026-06-23", "taip"),
                        R("2", "Klaviatūra", "49.90", "2026-07-03", "taip"),
                        R("3", "Telefonas", "650.00", "2026-07-14", "taip"),
                        R("3", "Ausinės", "79.00", "2026-08-22", "ne"),
                        R("4", "Planšetė", "320.00", "2026-08-29", "taip"),
                        R("4", "Spausdintuvas", "140.00", "2026-09-01", "taip"),
                        R("5", "Kėdė", "110.00", "2026-09-08", "ne"),
                        R("5", "Stalas", "245.50", "2026-09-12", "taip"),
                        R("6", "Nešiojamas kompiuteris", "1199.00", "2026-09-20", "taip"),
                        R("7", "Ausinės", "79.00", "2026-09-27", "taip"),
                        R("8", "Telefonas", "720.00", "2026-10-15", "taip"),
                        R("8", "Klaviatūra", "49.90", "2026-10-15", "ne")
                    })
            })),

        ("biblioteka", new SystemSpec("biblioteka", "Biblioteka",
            "Knygų, skaitytojų ir knygų išdavimo apskaita.",
            new List<SystemTable>
            {
                new("knygos",
                    new() { C("pavadinimas", "TEXT"), C("autorius", "TEXT"), C("zanras", "TEXT"), C("leidimo_metai", "INTEGER"), C("egzemplioriai", "INTEGER") },
                    new()
                    {
                        R("Anykščių šilelis", "Antanas Baranauskas", "Poezija", "1860", "3"),
                        R("Altorių šešėly", "Vincas Mykolaitis-Putinas", "Romanas", "1933", "2"),
                        R("Balta drobulė", "Kazys Binkis", "Romanas", "1931", "1"),
                        R("Metai", "Kristijonas Donelaitis", "Poezija", "1818", "2"),
                        R("Tadas Blinda", "Antanas Vienažindys", "Nuotykiai", "1996", "4"),
                        R("Kaip gyventi be skubėjimo", "Jonas Mekas", "Esė", "2005", "2"),
                        R("Mažoji princesė", "Rūta Šepetys", "Romanas", "2011", "5"),
                        R("Lietuvos istorija", "Zigmas Zinkevičius", "Istorija", "1998", "3")
                    }),
                new("skaitytojai",
                    new() { C("vardas", "TEXT"), C("pavarde", "TEXT"), C("el_pastas", "TEXT"), C("uzsiregistravo", "DATE") },
                    new()
                    {
                        R("Rasa", "Petrauskaitė", "rasa.petrauskaite@example.lt", "2026-01-10"),
                        R("Mindaugas", "Balčiūnas", "mindaugas.balciunas@example.lt", "2026-02-18"),
                        R("Ieva", "Navickaitė", "ieva.navickaite@example.lt", "2026-03-05"),
                        R("Paulius", "Girdvainis", "paulius.girdvainis@example.lt", "2026-06-30"),
                        R("Agnė", "Mockutė", "agne.mockute@example.lt", "2026-09-02")
                    }),
                new("isdavimai",
                    new() { C("knyga_id", "INTEGER"), C("skaitytojas_id", "INTEGER"), C("isduota", "DATE"), C("grazinti_iki", "DATE"), C("grazinta", "BOOLEAN") },
                    new()
                    {
                        R("1", "1", "2026-08-03", "2026-08-31", "taip"),
                        R("2", "2", "2026-08-15", "2026-09-12", "taip"),
                        R("5", "3", "2026-09-04", "2026-10-02", "ne"),
                        R("7", "1", "2026-09-10", "2026-10-08", "ne"),
                        R("3", "4", "2026-09-18", "2026-10-16", "taip"),
                        R("8", "5", "2026-10-01", "2026-10-29", "ne"),
                        R("4", "2", "2026-10-05", "2026-11-02", "ne")
                    })
            })),

        ("sandelis", new SystemSpec("sandelis", "Sandėlis",
            "Prekių likučiai ir jų judėjimas (įvežimas ir išvežimas).",
            new List<SystemTable>
            {
                new("prekes",
                    new() { C("pavadinimas", "TEXT"), C("kategorija", "TEXT"), C("kaina", "REAL"), C("kiekis", "INTEGER"), C("maziausias_kiekis", "INTEGER"), C("tiekejas", "TEXT") },
                    new()
                    {
                        R("Plytos raudonos", "Statybinės medžiagos", "0.45", "1200", "300", "Statmetalas"),
                        R("Cementas 25 kg", "Statybinės medžiagos", "5.20", "85", "40", "Statmetalas"),
                        R("Plaktukas", "Įrankiai", "12.90", "24", "10", "Įrankių namai"),
                        R("Gręžtuvas", "Įrankiai", "89.00", "6", "5", "Įrankių namai"),
                        R("Dažai baltos spalvos 10 l", "Dažai", "34.50", "18", "8", "Spalvų pasaulis"),
                        R("Šepetys plokščias", "Dažai", "3.80", "52", "20", "Spalvų pasaulis"),
                        R("Pirštinės darbinės", "Apsauga", "2.10", "140", "50", "Saugus darbas"),
                        R("Šalmas", "Apsauga", "11.00", "9", "10", "Saugus darbas")
                    }),
                new("judejimas",
                    new() { C("preke_id", "INTEGER"), C("tipas", "TEXT"), C("kiekis", "INTEGER"), C("data", "DATE") },
                    new()
                    {
                        R("1", "įvežta", "500", "2026-08-04"),
                        R("1", "išvežta", "300", "2026-08-19"),
                        R("2", "įvežta", "100", "2026-08-21"),
                        R("2", "išvežta", "15", "2026-09-02"),
                        R("4", "išvežta", "3", "2026-09-09"),
                        R("5", "įvežta", "20", "2026-09-15"),
                        R("8", "išvežta", "6", "2026-09-22"),
                        R("7", "įvežta", "80", "2026-10-06"),
                        R("3", "išvežta", "4", "2026-10-13")
                    })
            })),

        ("darbuotojai", new SystemSpec("darbuotojai", "Personalas",
            "Darbuotojų sąrašas, skyriai, atlyginimai ir atostogos.",
            new List<SystemTable>
            {
                new("darbuotojai",
                    new() { C("vardas", "TEXT"), C("pavarde", "TEXT"), C("skyrius", "TEXT"), C("pareigos", "TEXT"), C("alga", "REAL"), C("priimtas", "DATE"), C("dirba", "BOOLEAN") },
                    new()
                    {
                        R("Laura", "Butkienė", "Buhalterija", "Vyriausioji buhalterė", "2400", "2019-03-01", "taip"),
                        R("Tadas", "Rimkus", "IT", "Programuotojas", "3100", "2021-09-15", "taip"),
                        R("Giedrė", "Stonkutė", "IT", "Sistemų administratorė", "2700", "2022-02-07", "taip"),
                        R("Vytautas", "Lukošius", "Pardavimai", "Pardavimų vadovas", "2900", "2018-06-11", "taip"),
                        R("Simona", "Kairytė", "Pardavimai", "Pardavimų konsultantė", "1700", "2024-04-22", "taip"),
                        R("Rokas", "Daukša", "Sandėlis", "Sandėlininkas", "1600", "2023-01-09", "taip"),
                        R("Dovilė", "Mikalauskaitė", "Personalas", "Personalo specialistė", "2100", "2020-10-05", "ne")
                    }),
                new("atostogos",
                    new() { C("darbuotojas_id", "INTEGER"), C("nuo", "DATE"), C("iki", "DATE"), C("tipas", "TEXT") },
                    new()
                    {
                        R("1", "2026-07-06", "2026-07-17", "Kasmetinės"),
                        R("2", "2026-08-03", "2026-08-14", "Kasmetinės"),
                        R("4", "2026-09-14", "2026-09-18", "Kasmetinės"),
                        R("5", "2026-09-21", "2026-09-23", "Nemokamos"),
                        R("3", "2026-10-12", "2026-10-16", "Kasmetinės")
                    })
            })),

        ("uzduotys", new SystemSpec("uzduotys", "Projektai ir užduotys",
            "Projektų sąrašas ir jų užduotys su atsakingais asmenimis ir terminais.",
            new List<SystemTable>
            {
                new("projektai",
                    new() { C("pavadinimas", "TEXT"), C("vadovas", "TEXT"), C("pradzia", "DATE"), C("pabaiga", "DATE") },
                    new()
                    {
                        R("Svetainės atnaujinimas", "Ignas Valaitis", "2026-08-01", "2026-11-30"),
                        R("Mobilioji programėlė", "Aistė Grigaitė", "2026-09-01", "2027-02-28"),
                        R("Duomenų perkėlimas", "Ignas Valaitis", "2026-10-01", "2026-12-15")
                    }),
                new("uzduotys",
                    new() { C("projektas_id", "INTEGER"), C("pavadinimas", "TEXT"), C("atsakingas", "TEXT"), C("busena", "TEXT"), C("prioritetas", "INTEGER"), C("terminas", "DATE"), C("atlikta", "BOOLEAN") },
                    new()
                    {
                        R("1", "Parengti dizaino maketą", "Aistė Grigaitė", "Atlikta", "1", "2026-08-21", "taip"),
                        R("1", "Sukurti pagrindinį puslapį", "Tomas Kerpauskas", "Atlikta", "1", "2026-09-18", "taip"),
                        R("1", "Perkelti turinį", "Rūta Lukauskaitė", "Vykdoma", "2", "2026-10-30", "ne"),
                        R("2", "Parinkti technologijas", "Aistė Grigaitė", "Atlikta", "1", "2026-09-15", "taip"),
                        R("2", "Sukurti prisijungimo ekraną", "Tomas Kerpauskas", "Vykdoma", "1", "2026-11-06", "ne"),
                        R("2", "Parengti testavimo planą", "Rūta Lukauskaitė", "Laukia", "3", "2026-12-04", "ne"),
                        R("3", "Išsaugoti senus duomenis", "Ignas Valaitis", "Vykdoma", "1", "2026-10-23", "ne"),
                        R("3", "Patikrinti duomenų tikslumą", "Tomas Kerpauskas", "Laukia", "2", "2026-12-01", "ne")
                    })
            })),

        ("mokykla", new SystemSpec("mokykla", "Mokykla",
            "Mokinių sąrašas ir jų pažymiai.",
            new List<SystemTable>
            {
                new("mokiniai",
                    new() { C("vardas", "TEXT"), C("pavarde", "TEXT"), C("klase", "TEXT"), C("gimimo_data", "DATE") },
                    new()
                    {
                        R("Emilis", "Jakaitis", "9a", "2011-03-14"),
                        R("Austėja", "Pocevičiūtė", "9a", "2011-07-02"),
                        R("Lukas", "Gedvilas", "9b", "2011-11-23"),
                        R("Kamilė", "Urbonaitė", "9b", "2010-12-30"),
                        R("Dominykas", "Sabaliauskas", "10a", "2010-05-19"),
                        R("Gabija", "Norkutė", "10a", "2010-09-08")
                    }),
                new("pazymiai",
                    new() { C("mokinys_id", "INTEGER"), C("dalykas", "TEXT"), C("pazymys", "INTEGER"), C("data", "DATE") },
                    new()
                    {
                        R("1", "Matematika", "9", "2026-09-10"),
                        R("1", "Lietuvių kalba", "8", "2026-09-17"),
                        R("2", "Matematika", "10", "2026-09-10"),
                        R("2", "Istorija", "9", "2026-10-01"),
                        R("3", "Fizika", "7", "2026-09-24"),
                        R("3", "Matematika", "6", "2026-10-08"),
                        R("4", "Lietuvių kalba", "10", "2026-09-17"),
                        R("5", "Fizika", "8", "2026-10-15"),
                        R("6", "Istorija", "9", "2026-10-22"),
                        R("6", "Matematika", "8", "2026-10-22")
                    })
            }))
    };
}

/// <summary>Sistemos (kelių lentelių duomenų bazės) tikrinimas ir sukūrimas.</summary>
public sealed class SystemBuilder
{
    public const int MaxTables = 6;
    public const int MaxRowsPerTable = 30;

    private readonly DatabaseManager _databases;

    public SystemBuilder(DatabaseManager databases) => _databases = databases;

    /// <summary>Pasirenka laisvą duomenų bazės pavadinimą: bazinis, o jei užimtas – bazinis_2, bazinis_3 ...</summary>
    public string UniqueName(long owner, string baseName)
    {
        var existing = new HashSet<string>(_databases.ListDatabases(owner).Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
        var name = baseName;
        for (var i = 2; existing.Contains(name) && i < 100; i++)
            name = $"{baseName}_{i}";
        return name;
    }

    /// <summary>Paverčia užklausą (šablonas arba lentelių aprašas) patikrinta sistema.</summary>
    public SystemSpec Resolve(SystemRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.Template))
        {
            var template = SystemTemplates.Find(request.Template)
                           ?? throw new UserFacingException($"Šablonas „{request.Template}“ nerastas.", 404);
            var name = string.IsNullOrWhiteSpace(request.Name) ? template.Name : request.Name.Trim();
            return template with { Name = name };
        }

        if (request.Tables is null || request.Tables.Count == 0)
            throw new UserFacingException("Nurodykite šabloną arba bent vieną lentelę.");

        return new SystemSpec(request.Name?.Trim() ?? "", null, null, request.Tables);
    }

    /// <summary>Patikrina visus pavadinimus, tipus ir reikšmes nieko nekurdama. Grąžina paruoštas eilutes kiekvienai lentelei.</summary>
    internal List<(SystemTable Table, List<ColumnDefinition> Columns, List<DatabaseManager.ColumnMeta> Metas, List<object?[]> Rows)> Validate(long owner, SystemSpec spec)
    {
        DatabaseManager.SchemaFor(owner, spec.Name); // tikrina bazės pavadinimą

        if (spec.Tables.Count == 0)
            throw new UserFacingException("Sistemoje turi būti bent viena lentelė.");
        if (spec.Tables.Count > MaxTables)
            throw new UserFacingException($"Sistemoje gali būti daugiausia {MaxTables} lentelių.");

        var tableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(SystemTable, List<ColumnDefinition>, List<DatabaseManager.ColumnMeta>, List<object?[]>)>();

        foreach (var table in spec.Tables)
        {
            var tableName = (table.Name ?? "").Trim();
            DatabaseManager.ValidateIdentifier(tableName, "lentelės pavadinimas");
            if (!tableNames.Add(tableName))
                throw new UserFacingException($"Lentelės pavadinimas „{tableName}“ kartojasi.");

            var requested = table.Columns ?? new List<ColumnDefinition>();
            if (requested.Count == 0)
                throw new UserFacingException($"Lentelėje „{tableName}“ turi būti bent vienas stulpelis.");
            if (requested.Count > DatabaseManager.MaxCreateColumns)
                throw new UserFacingException(
                    $"Lentelėje „{tableName}“ gali būti daugiausia {DatabaseManager.MaxCreateColumns} stulpelių.");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id" };
            var definitions = new List<ColumnDefinition>();
            var metas = new List<DatabaseManager.ColumnMeta>();
            foreach (var column in requested)
            {
                var columnName = (column.Name ?? "").Trim();
                DatabaseManager.ValidateIdentifier(columnName, "stulpelio pavadinimas");
                var type = DatabaseManager.NormalizeType(column.Type);
                if (!seen.Add(columnName))
                    throw new UserFacingException(
                        $"Lentelėje „{tableName}“ stulpelio pavadinimas „{columnName}“ kartojasi arba yra rezervuotas (id kuriamas automatiškai).");

                definitions.Add(new ColumnDefinition(columnName, type));
                metas.Add(new DatabaseManager.ColumnMeta(columnName, type, "", false, true));
            }

            var rows = table.Rows ?? new List<List<string?>>();
            if (rows.Count > MaxRowsPerTable)
                throw new UserFacingException($"Lentelėje „{tableName}“ gali būti iki {MaxRowsPerTable} pavyzdinių eilučių.");

            var prepared = new List<object?[]>();
            for (var r = 0; r < rows.Count; r++)
            {
                var source = rows[r];
                if (source.Count > metas.Count)
                    throw new UserFacingException($"Lentelės „{tableName}“ {r + 1}. eilutėje reikšmių yra daugiau nei stulpelių.");

                var row = new object?[metas.Count];
                for (var c = 0; c < metas.Count; c++)
                {
                    var text = c < source.Count ? source[c] : null;
                    if (string.IsNullOrWhiteSpace(text))
                        continue;

                    try
                    {
                        row[c] = DatabaseManager.ConvertValue(metas[c], JsonSerializer.SerializeToElement(text));
                    }
                    catch (UserFacingException ex)
                    {
                        throw new UserFacingException($"Lentelės „{tableName}“ {r + 1}. eilutė: {ex.Message}");
                    }
                }

                prepared.Add(row);
            }

            result.Add((table with { Name = tableName }, definitions, metas, prepared));
        }

        return result;
    }

    public CreatedSystem Create(long owner, SystemSpec spec, bool enforceLimit)
    {
        var validated = Validate(owner, spec);

        _databases.CreateDatabase(owner, spec.Name.Trim(), enforceLimit);
        var name = spec.Name.Trim();

        try
        {
            var rowCount = 0;
            foreach (var (table, columns, metas, rows) in validated)
            {
                _databases.CreateTable(owner, name, new CreateTableRequest(table.Name, columns));
                if (rows.Count > 0)
                {
                    _databases.InsertPrepared(owner, name, table.Name, metas, rows);
                    rowCount += rows.Count;
                }
            }

            return new CreatedSystem(name, validated.Select(v => v.Table.Name).ToList(), rowCount);
        }
        catch (Exception)
        {
            try
            {
                _databases.DeleteDatabase(owner, name);
            }
            catch (Exception)
            {
                // pagrindinė klaida svarbesnė
            }

            throw;
        }
    }
}

public sealed record CreatedSystem(string Name, List<string> Tables, int Rows);
