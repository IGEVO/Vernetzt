---
title: "Vereinsdetails"
description: "Vereinsdaten, Abteilungen und Ansprechpersonen in Vernetzt verwalten."
---

# Vereinsdetails

Auf der Detailseite eines Vereins kannst du Stammdaten, Infos, Abteilungen und Ansprechpersonen einsehen oder verwalten.

![Vereinsseite mit Infos, Kontakt und Adresse sowie Abteilungen](/assets/images/screenshots/verein-uebersicht.png)

## Bereich 1: Vereinskopf

- Vereinsname, ggf. Abkürzung (z. B. „TVM“) und Vereinstyp
- Navigation zurück zur Vereinsliste
- (rollenabhängig) **Bearbeiten** / **Löschen**

## Bereich 2: Details

- **Infos**: ein freier Text über den Verein, z. B. Angebot oder Hinweise für Interessierte. Zeilenumbrüche bleiben erhalten, Webadressen werden automatisch zu Links.
- Adresse
- Kontakt (E-Mail, Webseite)
- Social-Media-Profile (z. B. Instagram, Facebook, YouTube) als anklickbare Symbole
- Erstell- und Änderungszeitpunkt

Mit **Bearbeiten** öffnest du den Dialog, in dem du diese Angaben änderst:

![Dialog „Verein bearbeiten“](/assets/images/screenshots/verein-bearbeiten.png)

## Social-Media-Links pflegen (rollenabhängig)

1. Klicke in der Karte **Kontakt und Adresse** auf **Bearbeiten**.
2. Klicke unter **Social Media** auf **Social-Media-Link hinzufügen**.
3. Füge die vollständige Profil-Adresse ein, z. B. `https://www.instagram.com/dein-verein`.
   Die Plattform wird bei bekannten Adressen automatisch erkannt. Sonst wählst du sie unter **Plattform** aus.
4. Über das **×** neben einem Eintrag entfernst du einen Link wieder.
5. Speichere.

Verfügbar sind Facebook, Instagram, YouTube, TikTok, X, Mastodon, Bluesky, Threads und WhatsApp (z. B. ein Kanal). Du kannst bis zu 10 Links eintragen.

::: callout info "Öffentlich sichtbar"
Social-Media-Links gehören wie die Webseite zu den öffentlichen Stammdaten. Sie erscheinen auch im öffentlichen Vereinsportal.
:::

## Genutzte Standorte (rollenabhängig)

Im Bearbeitungsdialog trägst du unter **Genutzte Standorte** ein, welche Hallen, Plätze oder anderen [Standorte](/admin/standorte) der Verein nutzt. Die Standorte erscheinen in der Karte **Kontakt und Adresse** und dienen als Filter beim [E-Mail-Versand](/app/email-versenden), etwa für eine Hallensperrung.

::: callout info "Nur intern, ohne Vererbung"
Standorte erscheinen nicht im öffentlichen Portal. Ein Standort am Verein gilt nicht für dessen Abteilungen und Gruppen. Trage ihn dort bei Bedarf zusätzlich ein.
:::

## Bereich 3: Abteilungen

- Liste aller Abteilungen des Vereins mit der Anzahl ihrer Gruppen und dem Anfang des Infotexts
- direkte Navigation zur Abteilungsdetailseite
- (rollenabhängig) **Abteilung anlegen**
- (rollenabhängig) Abteilung löschen

Gruppen wie Mannschaften oder Kurse findest du auf der Seite ihrer Abteilung (siehe [Gruppen](/app/gruppen)).

## Bereich 4: Ansprechpersonen

- Personen mit Zuordnung zum Verein
- Position, Kontaktdaten
- optionale angezeigte Bezeichnung: überschreibt die angezeigte Position, z. B. „Kommandant“ bei der Position „Vorsitz“. Filter (etwa beim E-Mail-Versand) richten sich weiter nach der Position.
- Kennzeichnung von Bearbeitungsrechten
- Kennzeichnung **Standort-Infos**: Die Person erhält Infos zu den genutzten Standorten. Ist niemand markiert, gehen solche Infos an alle Ansprechpersonen.
- (rollenabhängig) hinzufügen, bearbeiten, entfernen

![Reiter Kontaktpersonen mit drei Ansprechpersonen](/assets/images/screenshots/verein-kontaktpersonen.png)

### Kontaktperson hinzufügen (rollenabhängig)

1. Öffne den Reiter **Kontaktpersonen** und klicke auf **Kontaktperson hinzufügen**.
2. Prüfe unter **Bestehende Person**, ob die Person schon registriert ist. Dann wählst du sie dort aus.
3. Sonst wechselst du zu **Neu einladen** und trägst die **persönliche E-Mail-Adresse** der Person ein.
4. Hat das Amt eine eigene Adresse, z. B. kasse@verein.de, trägst du sie bei **Amtsadresse für diese Zuordnung** ein.
5. Wähle die **Position** und lege fest, ob die Person den Verein bearbeiten darf.
6. Klicke auf **Einladen und zuordnen** bzw. **Zuordnen**.

![Dialog „Kontaktperson hinzufügen“ im Tab „Neu einladen“](/assets/images/screenshots/kontaktperson-einladen.png)

Die Person muss der Zuordnung zustimmen, bevor sie aktiv wird (siehe [Zustimmung zu Zuordnungen](/app/zuordnungen-zustimmen)).

## Bereich 5: Termine

Die Termine des Vereins findest du im Reiter **Termine**. Dort stehen dir die Ansichten **Kalender** und **Liste** zur Verfügung, vergangene Termine blendest du über den Zeitraum ein.

![Reiter Termine mit Monatsansicht](/assets/images/screenshots/verein-termine.png)

::: callout info "Alle Termine sind öffentlich"
Jeder Termin, den du in Vernetzt einträgst, ist öffentlich sichtbar: in Vernetzt, im öffentlichen Vereinsportal und in den Kalender-Abos.
Vernetzt ist nicht für vereinsinterne Termine gedacht (z. B. Vorstandssitzungen oder Trainerbesprechungen). Plane solche Termine bitte weiter in euren eigenen Werkzeugen.
:::

Mit **Highlight** hebst du besonders wichtige Termine hervor. Sie erscheinen im Hauptkalender und im Portal unter den Highlights. Der Betreiber kann Highlights samt ihren Bildern außerdem auf seinen Facebook- und Instagram-Kanälen veröffentlichen. Lade deshalb nur Bilder hoch, die dafür freigegeben sind.

## Bereich 6: iCal-Kalenderlinks

Die iCal-Verwaltung findest du im Reiter **Termine** unter **iCal-Abos**.

- Du kannst Links für **Nur Verein** oder **Verein mit allen Abteilungen** anlegen
- Über **Rotieren** erzeugst du einen neuen Link und machst den alten ungültig
- Über **Widerrufen** deaktivierst du den Link vollständig

::: callout info "Praktischer Einsatz"
Mit dem iCal-Link lassen sich die Vereinstermine z. B. in Outlook, Apple Kalender oder auf der eigenen Vereinswebseite einbinden. Neue und geänderte Termine erscheinen dort automatisch.
:::

## Amtsadressen bei Kontaktpersonen

Kontaktpersonen mit bestätigter Amtsadresse (z. B. vorstand@verein.de) erkennst du am Chip **Amtsadresse**. Bist du selbst als Ansprechperson eingetragen, pflegst du deine Amtsadresse unter **Mein Konto → Zuordnungen**. Mehr dazu unter [Persönliche Adresse und Amtsadresse](/app/amtsadressen).

::: callout warning "Löschen"
Beim Löschen eines Vereins werden auch zugehörige Abteilungen und Gruppen und Kontaktzuordnungen entfernt.
:::
