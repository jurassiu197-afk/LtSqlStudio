# LtSqlStudio – duomenų bazės informacinė sistema, valdoma lietuviškomis komandomis

LtSqlStudio yra interneto programa, kuria duomenų bazę valdote **paprastomis lietuviškomis komandomis**: rašote jas
arba sakote balsu. SQL mokėti nereikia. Pavyzdžiui:

| Sakote arba rašote | Kas įvyksta |
|---|---|
| „Sukurk naują įrašą“ | Atsidaro naujo įrašo forma |
| „Išfiltruok rugsėjo mėn. įrašus“ | Lentelėje paliekami tik rugsėjo mėnesio įrašai |
| „3 brangiausi užsakymai“ | Surikiuojama pagal kainą ir parodomi pirmi trys |
| „Ataskaita: užsakymų suma pagal mėnesį“ | Parodoma diagrama ir lentelė (galima atsisiųsti CSV arba spausdinti) |
| „Ištrink neapmokėtus užsakymus“ | Parodoma, kas bus ištrinta, ir paprašoma patvirtinti |
| „Sukurk bibliotekos sistemą“ | Sukuriamos susijusios lentelės su pavyzdiniais duomenimis |

Programa sukurta Lietuvos kolegijos bakalauro darbui „Natūralios kalbos užklausomis (ne SQL) valdoma duomenų bazės
informacinė sistema“.

![Komanda „išfiltruok rugsėjo mėn. įrašus“](docs/img/komandos-filtras.png)

## Ką programa moka

- **Komandos lietuviškai**: įrašų forma, filtravimas, rikiavimas, „pirmi N“ įrašų rodymas, redagavimas, trynimas.
- **Valdymas balsu**: mikrofono mygtukas (naršyklės balso atpažinimas, lietuvių kalba; Chrome, Edge, Safari).
- **Ataskaitos su diagramomis**: stulpelinė, linijinė, skritulinė diagrama ir lentelė; CSV atsisiuntimas, spausdinimas / PDF.
- **Informacinių sistemų šablonai**: klientai ir užsakymai, biblioteka, sandėlis, darbuotojai, užduotys, mokykla. Taip pat
  galima aprašyti savo sistemą žodžiais („sukurk sistemą šunų prieglaudai“).
- **Saugus duomenų keitimas**: keli įrašai keičiami ar trinami tik pasirodžius peržiūrai ir paspaudus „Patvirtinti“.
- **Sudėtingi klausimai**: jei komandų neužtenka („kuris klientas išleido daugiausiai pinigų?“), klausimas paverčiamas
  tik skaitančia užklausa (kaip pirmoje programos versijoje).
- Vartotojų registracija, kiekvieno vartotojo atskiri duomenys, administratoriaus puslapis, užklausų žurnalas.

## Kaip tai veikia (trumpai)

Dirbtinio intelekto modelis (Google Gemini) **nerašo SQL ir nevykdo jokio kodo**. Jis tik pasirenka vieną komandą iš
fiksuoto sąrašo ir užpildo jos parametrus (pvz., „filtruoti, stulpelis `uzsakymo_data`, mėnuo = 9“). Programa patikrina
tą atsakymą pagal tikrą lentelių schemą ir pati įvykdo veiksmą parametrizuotomis užklausomis. Todėl modelio klaida
negali pakeisti ar ištrinti duomenų be vartotojo patvirtinimo. Plačiau: [docs/ARCHITEKTURA.md](docs/ARCHITEKTURA.md).

## Greitas paleidimas (Windows + XAMPP)

Reikia: [.NET 10 SDK](https://dotnet.microsoft.com/download), [XAMPP](https://www.apachefriends.org/) (MySQL / MariaDB),
nemokamas [Gemini API raktas](https://aistudio.google.com/apikey) ir Chrome arba Edge naršyklė.

1. XAMPP valdymo skydelyje prie **MySQL** paspauskite **Start**.
2. Atidarykite `http://localhost/phpmyadmin`, skiltį **SQL**, įklijuokite visą failą
   [`LtSqlStudio/Database/setup.sql`](LtSqlStudio/Database/setup.sql) ir paspauskite **Vykdyti**.
3. Įrašykite Gemini raktą į „User Secrets“ (raktas nepatenka į saugyklą):
   ```
   cd LtSqlStudio
   dotnet user-secrets set "Gemini:ApiKey" "JŪSŲ_RAKTAS"
   ```
4. Paleiskite programą: dukart spustelėkite `paleisti.bat` arba komandų eilutėje `dotnet run --project LtSqlStudio`.
5. Atsidarykite `http://localhost:5080`, užsiregistruokite (**pirmas užsiregistravęs vartotojas tampa administratoriumi**)
   ir pagrindiniame puslapyje paspauskite „Pridėti pavyzdinę“ arba pasirinkite sistemos šabloną.

Išsamesnė instrukcija ir dažniausių klaidų sprendimai: [docs/DIEGIMAS.md](docs/DIEGIMAS.md).

## Dokumentacija

| Failas | Turinys |
|---|---|
| [docs/DIEGIMAS.md](docs/DIEGIMAS.md) | Diegimas, nustatymai, dažnos klaidos |
| [docs/VARTOTOJO_VADOVAS.md](docs/VARTOTOJO_VADOVAS.md) | Vartotojo vadovas: komandos, balsas, ataskaitos, sistemos |
| [docs/DEMO_SCENARIJUS.md](docs/DEMO_SCENARIJUS.md) | 3 minučių demonstracijos scenarijus |
| [docs/ARCHITEKTURA.md](docs/ARCHITEKTURA.md) | Komandų sluoksnis, saugumas, kodėl modelis nerašo SQL |

Pačioje programoje ta pati instrukcija pasiekiama nuorodoje **„Kaip naudotis“**.

## Eksperimentai su tikru modeliu

Aplanke [`eksperimentai/`](eksperimentai) yra du paleidžiami failai, kurie per programos API siunčia komandas, lygina
rezultatus su etaloninėmis užklausomis ir įrašo CSV ataskaitą:

```
dotnet run eksperimentai/Eksperimentas2.cs      # 48 komandos (filtras, formos, keitimas, ataskaitos, sistemos, saugumas)
dotnet run eksperimentai/Eksperimentas.cs       # 30 klausimų, paverčiamų SQL (laisvų klausimų režimas)
```

Programa turi būti paleista ir turėti galiojantį Gemini raktą. Tarp užklausų daroma pauzė dėl nemokamo plano ribos
(`Limits:AskPerMinute`, pagal nutylėjimą 10 per minutę); 48 komandoms reikia apie 6 minutes.

## Saugumas ir privatumas

- API raktas niekada neįrašomas į saugyklą: naudokite „User Secrets“, aplinkos kintamąjį `GEMINI_API_KEY` arba
  `appsettings.Development.json` (jis įtrauktas į `.gitignore`).
- Modeliui siunčiama lentelių schema, iki 3 pavyzdinių eilučių iš kiekvienos lentelės ir jūsų komandos tekstas
  (pavyzdinių eilučių kiekis keičiamas nustatymu `Ai:SampleRows`, `0` = nesiųsti jokių duomenų).
- Balsas siunčiamas ne šiai programai, o jūsų naršyklės balso atpažinimo paslaugai (kai kuriose naršyklėse garsas siunčiamas naršyklės gamintojo paslaugai internete; kokia paslauga naudojama, priklauso nuo naršyklės).
- Laisvų klausimų SQL vykdomas atskira MySQL paskyra `ltsql_ro`, kuri turi tik `SELECT` teisę.
- `Database/setup.sql` slaptažodžiai yra pavyzdiniai, skirti kompiuteriui, kuriame programa kuriama ir bandoma.
  Jei programą diegiate į serverį, juos pakeiskite (ir `appsettings.json` skiltyje `MySql`).
