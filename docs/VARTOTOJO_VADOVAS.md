# Vartotojo vadovas

LtSqlStudio leidžia kurti duomenų bazes ir jas valdyti **lietuviškomis komandomis**: galite rašyti arba sakyti.
SQL mokėti nereikia. Šis vadovas skirtas vartotojui, kuris programą jau paleido (žr. [DIEGIMAS.md](DIEGIMAS.md)).

## 1. Pirmi žingsniai

1. Atsidarykite `http://localhost:5080` ir **užsiregistruokite** (vartotojo vardas, el. paštas, slaptažodis).
2. Pagrindiniame puslapyje pasirinkite vieną iš būdų:
   - **„Pridėti pavyzdinę“** – sukuria duomenų bazę `pavyzdys` su lentelėmis `klientai` ir `uzsakymai`;
   - **sistemos šablonas** (kortelė „Biblioteka“, „Sandėlis“ ir kt.) – sukuria kelias susijusias lenteles su pavyzdiniais įrašais;
   - **„Nauja duomenų bazė“** – kūrimo vedlys: nurodote lentelės pavadinimą, stulpelius ir pradinius duomenis.
3. Atidarykite duomenų bazę (paspauskite jos kortelę). Pagal nutylėjimą rodomas skirtukas **Duomenys** su komandų juosta.

Kiekvienas vartotojas mato tik savo duomenų bazes. Viename paskyroje galima turėti iki 10 duomenų bazių.

## 2. Komandų juosta

Virš lentelių yra komandų juosta. Įrašykite komandą ir spauskite **Vykdyti** (arba Enter). Po juosta rodomi pavyzdžiai,
kuriuos galima paspausti. Rodyklės ↑ ir ↓ grąžina ankstesnes komandas. Komandą „pagalba“ galima parašyti bet kada.

Programa supranta įprastą kalbą: tikslios formuluotės nereikia. Modelis paprastai grąžina vardus ir pavardes
vardininko linksniu („Jono Petraičio“ → „Jonas Petraitis“), nes taip jie įrašyti lentelėje.

### Komandų pavyzdžiai

| Grupė | Pavyzdžiai |
|---|---|
| Rodymas ir filtravimas | „parodyk visus klientus“, „rodyk klientus iš Kauno“, „išfiltruok rugsėjo mėn. įrašus“, „užsakymai nuo 100 iki 300 eurų“, „rodyk neapmokėtus užsakymus“, „klientai, kurių pavardė baigiasi auskaitė“ |
| Kelios sąlygos | „neapmokėti užsakymai, kurių kaina didesnė nei 100“, „klientai iš Kauno arba Vilniaus“ |
| Rikiavimas | „surikiuok pagal kainą nuo didžiausios“, „3 brangiausi užsakymai“, „5 naujausi klientai“ |
| Filtro valymas | „išvalyk filtrą“ |
| Naujas įrašas | „sukurk naują įrašą“, „pridėk klientą Joną iš Kauno“, „naujas užsakymas: monitorius už 250 eurų“ |
| Redagavimas | „pakeisk Jono Petraičio miestą į Vilnių“, „visiems klientams iš Kauno pakeisk miestą į Vilnių“ |
| Trynimas | „ištrink visus neapmokėtus užsakymus“, „ištrink užsakymą, kurio id yra 20“ |
| Ataskaitos | „ataskaita: užsakymų suma pagal mėnesį“, „kiek klientų yra kiekviename mieste, skritulinė diagrama“, „vidutinė užsakymo kaina pagal produktą“ |
| Sistemos ir lentelės | „sukurk bibliotekos sistemą“, „sukurk sistemą šunų prieglaudai“, „sukurk lentelę tiekėjai“, „pridėk lentelei klientai stulpelį telefonas“ |
| Atsisiuntimas | „atsisiųsk CSV“, „atspausdink“ |
| Sudėtingas klausimas | „kuris klientas išleido daugiausiai pinigų?“ |

## 3. Valdymas balsu

1. Paspauskite mikrofono mygtuką kairėje nuo komandų juostos. Mygtukas pulsuoja ir rodoma „Klausau…“.
2. Pasakykite komandą lietuviškai, pavyzdžiui: „išfiltruok rugsėjo mėnesio įrašus“.
3. Pasakyta komanda įrašoma į juostą. Jei pažymėta **„Mikrofonu pasakytą komandą vykdyti iškart“**, ji ir įvykdoma;
   jei ne – patikrinkite tekstą ir spauskite **Vykdyti**.

Reikalavimai: Chrome, Edge arba Safari; interneto ryšys; naršyklėje leistas mikrofonas. Atpažinimą atlieka jūsų
naršyklė; kai kuriose naršyklėse (pavyzdžiui, Chrome) garsas siunčiamas naršyklės gamintojo atpažinimo paslaugai internete, o ne LtSqlStudio programai. Jei atpažintas
tekstas neteisingas, pataisykite jį rankiniu būdu. Firefox balso atpažinimo neturi, bet komandas galima rašyti.

## 4. Filtrai, rikiavimas ir formos

- Aktyvūs filtrai rodomi kaip **ženkliukai** virš lentelės (pvz., „uzsakymo_data: rugsėjo mėn.“). Spauskite „×“, kad
  nuimtumėte vieną, arba **„Išvalyti“** – visus.
- Stulpelio antraštę galima spustelėti: didėjimo → mažėjimo tvarka → rikiavimas nuimamas.
- **„Naujas įrašas“** atidaro formą. Laukai, kuriuos užpildė jūsų komanda, pažymėti „iš komandos“; patikrinkite juos ir
  spauskite **Išsaugoti**. Komanda „sukurk naują įrašą“ pati nieko neįrašo.
- **CSV** ir **Spausdinti** naudoja tai, kas dabar rodoma (kartu su filtru ir rikiavimu). CSV atsidaro Excel programoje su lietuviškomis raidėmis.

## 5. Keitimas ir trynimas

- Jei komanda keičia **vieną įrašą**, atidaroma to įrašo redagavimo forma su jau įrašyta nauja reikšme. Duomenys pasikeičia
  tik paspaudus **Išsaugoti**.
- Jei keičiami ar trinami **keli įrašai**, parodoma kortelė su pranešimu „Bus pakeista / ištrinta N įrašų“, esamų įrašų
  peržiūra ir mygtukais **Patvirtinti** ir **Atšaukti**. Patvirtinimas galioja 10 minučių ir panaudojamas vieną kartą.
- Komanda be sąlygos („ištrink klientus“) neįvykdoma: programa paprašo aiškiai nurodyti, ar norite paveikti visus įrašus
  („ištrink visus klientus“), ir vis tiek prašo patvirtinimo.
- Sąlygas programa tikrina pagal tikrus stulpelius. Jei komandoje paminėtas stulpelis, kurio nėra, nieko nekeičiama ir
  parodomas paaiškinimas.

## 6. Ataskaitos

Komanda „ataskaita: …“ arba klausimas apie sumas, vidurkius, skaičius pagal kategoriją parodo kortelę su diagrama.

- Diagramos tipą galima pakeisti mygtukais: **Stulpelinė, Linija, Skritulinė, Lentelė** (be naujos užklausos).
- **Atsisiųsti CSV** išsaugo ataskaitos lentelę; **Spausdinti / PDF** atidaro naršyklės spausdinimo langą (pasirinkite „Išsaugoti kaip PDF“).
- Ataskaita gali apimti vieną lentelę: skaičius (`count`), sumą, vidurkį, mažiausią ar didžiausią reikšmę, sugrupuotą
  pagal stulpelį arba pagal datos mėnesį / metus / dieną.

![Ataskaita su diagrama](img/ataskaita.png)

## 7. Kokias informacines sistemas galima sukurti

**Paruošti šablonai** (kiekvienas turi pavyzdinių įrašų):

| Šablonas | Lentelės |
|---|---|
| Klientai ir užsakymai | klientai, uzsakymai |
| Biblioteka | knygos, skaitytojai, isdavimai |
| Sandėlis | prekes, judejimas |
| Personalas | darbuotojai, atostogos |
| Projektai ir užduotys | projektai, uzduotys |
| Mokykla | mokiniai, pazymiai |

**Sistema pagal aprašymą.** Pradžios puslapyje (arba komandų juostoje) parašykite, ko reikia: „sukurk sistemą šunų
prieglaudai“, „sukurk sistemą, kuri laikytų gydytojų vizitus“. Modelis pasiūlo lenteles ir stulpelius, jūs peržiūrite
pasiūlymą ir patvirtinate. Ribos: iki 6 lentelių, iki 12 stulpelių lentelėje, iki 30 pavyzdinių įrašų lentelėje.
Stulpelių tipai: sveikasis skaičius, skaičius su kableliu, tekstas, data, taip / ne. Kiekviena lentelė gauna
automatinį numerį `id`. Ryšiai tarp lentelių žymimi stulpeliu su numeriu (pvz., `klientas_id`); išoriniai raktai
(FOREIGN KEY) nekuriami.

Sukurtą sistemą visada galima pritaikyti: pridėti stulpelį („pridėk lentelei klientai stulpelį telefonas“), sukurti
naują lentelę, pervadinti ar ištrinti lentelę.

![Sistemų šablonai](img/pradzia-sablonai.png)

## 8. Sudėtingi klausimai

Kai komandų neužtenka (pvz., reikia sujungti dvi lenteles: „parodyk Jono Petraičio užsakymus“), klausimas perduodamas
klausimų režimui: modelis sudaro **tik skaitančią** užklausą, programa ją patikrina ir įvykdo, o atsakymas rodomas su
(suskleista) užklausa. Šiuo režimu duomenys niekada nekeičiami. Visi klausimai prieinami ir skirtuke **Klausimai**
bei pagrindinio puslapio istorijoje.

## 9. Administratorius

Pirmasis užsiregistravęs vartotojas yra administratorius ir mato nuorodą **Administravimas**: vartotojų sąrašą
(išjungti paskyrą, keisti slaptažodį), visas duomenų bazes ir visų vartotojų užklausų žurnalą (klausimas ar komanda, būsena, trukmė). Žurnale taip pat saugoma atpažinta
komanda ir modelio grąžintas JSON (duomenų bazės lentelė `query_log`).

## 10. Dažnos problemos

| Problema | Sprendimas |
|---|---|
| „Nesupratau komandos“ | Perfrazuokite trumpiau, nurodykite lentelės ir stulpelio pavadinimą; komanda „pagalba“ parodo pavyzdžius |
| „Per daug klausimų per trumpą laiką“ | Palaukite nurodytą laiką |
| Mikrofono mygtukas pilkas | Naršyklė balso nepalaiko (Firefox) – naudokite Chrome, Edge ar Safari |
| „Nieko neišgirdau“ | Patikrinkite mikrofoną ir kalbėkite iškart paspaudę mygtuką |
| Rezultato nėra, nors komanda atrodo teisinga | Patikrinkite ženkliukus virš lentelės – gali likti ankstesnis filtras; spauskite „Išvalyti“ |
