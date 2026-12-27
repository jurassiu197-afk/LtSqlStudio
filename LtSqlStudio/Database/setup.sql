-- =====================================================================================
--  LtSqlStudio – pradinis MySQL / MariaDB paruošimas
--
--  Kaip įvykdyti (vieną kartą): phpMyAdmin → viršuje skiltis „SQL“ → įklijuokite VISĄ šį
--  failą → apačioje dešinėje spauskite „Vykdyti“ („Go“). Skriptą saugu paleisti ir pakartotinai.
--
--  Ką jis sukuria:
--    1) duomenų bazę „ltsqlstudio“ – programos pačios duomenims (užklausų žurnalui);
--    2) naudotoją „ltsql“   – kuria bazes/lenteles ir keičia duomenis (tik bazėse ltsql_...);
--    3) naudotoją „ltsql_ro“ – turi TIK SELECT teisę; juo vykdomos DI sugeneruotos užklausos,
--       todėl net klaidingas DI atsakymas negali pakeisti ar ištrinti duomenų.
--
--  Puslapyje sukurtos bazės MySQL viduje vadinasi „ltsql_<vardas>“ (pvz., ltsql_pavyzdys).
--  Slaptažodžiai žemiau yra pavyzdiniai. Jei juos keičiate, pakeiskite ir faile appsettings.json
--  (skiltis „MySql“: Password ir ReadOnlyPassword).
-- =====================================================================================

-- 1) Programos duomenų bazė
CREATE DATABASE IF NOT EXISTS `ltsqlstudio` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- 2) Naudotojai. Kiekvienas sukuriamas dviem adresams, nes prie tos pačios mašinos
--    „localhost“ ir „127.0.0.1“ MySQL laiko skirtingais.
CREATE USER IF NOT EXISTS 'ltsql'@'localhost'    IDENTIFIED BY 'LtsqlDev2026';
CREATE USER IF NOT EXISTS 'ltsql'@'127.0.0.1'    IDENTIFIED BY 'LtsqlDev2026';
CREATE USER IF NOT EXISTS 'ltsql_ro'@'localhost' IDENTIFIED BY 'LtsqlRoDev2026';
CREATE USER IF NOT EXISTS 'ltsql_ro'@'127.0.0.1' IDENTIFIED BY 'LtsqlRoDev2026';

-- Jei naudotojai jau buvo, nustatome slaptažodžius iš naujo, kad jie tikrai sutaptų su šiuo skriptu.
ALTER USER 'ltsql'@'localhost'    IDENTIFIED BY 'LtsqlDev2026';
ALTER USER 'ltsql'@'127.0.0.1'    IDENTIFIED BY 'LtsqlDev2026';
ALTER USER 'ltsql_ro'@'localhost' IDENTIFIED BY 'LtsqlRoDev2026';
ALTER USER 'ltsql_ro'@'127.0.0.1' IDENTIFIED BY 'LtsqlRoDev2026';

-- 3) Teisės
--    `ltsql\_%` reiškia „visos bazės, kurių pavadinimas prasideda ltsql_“ (\ reikalingas, kad _ būtų
--    paprastas simbolis, o ne pakaitos ženklas). Taip programa mato tik savo sukurtas bazes.
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, DROP, ALTER, INDEX ON `ltsql\_%`.* TO 'ltsql'@'localhost';
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, DROP, ALTER, INDEX ON `ltsql\_%`.* TO 'ltsql'@'127.0.0.1';

GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, INDEX ON `ltsqlstudio`.* TO 'ltsql'@'localhost';
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, INDEX ON `ltsqlstudio`.* TO 'ltsql'@'127.0.0.1';

GRANT SELECT ON `ltsql\_%`.* TO 'ltsql_ro'@'localhost';
GRANT SELECT ON `ltsql\_%`.* TO 'ltsql_ro'@'127.0.0.1';

FLUSH PRIVILEGES;

-- =====================================================================================
--  Jei kada norėsite viską pašalinti, įvykdykite (nuimkite „-- “ nuo eilučių):
--
--  DROP DATABASE IF EXISTS `ltsqlstudio`;
--  DROP USER IF EXISTS 'ltsql'@'localhost';
--  DROP USER IF EXISTS 'ltsql'@'127.0.0.1';
--  DROP USER IF EXISTS 'ltsql_ro'@'localhost';
--  DROP USER IF EXISTS 'ltsql_ro'@'127.0.0.1';
--
--  (Bazes „ltsql_...“ ištrinkite puslapyje arba phpMyAdmin.)
-- =====================================================================================
