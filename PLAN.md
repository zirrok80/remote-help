# Remote Help – Umsetzungsplan

## Ziel und Annahmen

Zwei feste Windows-10/11-PCs, Hilfe über das Internet. Der Helfer sieht einen freigegebenen Monitor und bedient Maus und Tastatur. Falls das Bild bereits über einen Videoanruf kommt, kann die Bildübertragung entfallen. Dann brauchen wir eine kalibrierte Fläche für die Mausposition.

Kein Ton, kein Hintergrunddienst und kein unbeaufsichtigter Zugriff.

## Zwischenablage ab 1.2.0

Beide PCs benötigen die neue Version und eine aktive Sitzung mit Tastaturfreigabe. Lokal kopieren und im Fernbild Strg+V drücken, oder im Fernbild eine Auswahl mit Strg+C kopieren, die Bestätigung abwarten und lokal einfügen. Kein fortlaufender Abgleich. Der Helfer kann so auch Dateien vom freigegebenen PC erhalten.

Unterstützt werden Klartext oder bis zu 100 lokale Dateien mit eindeutigen Namen (32 MiB insgesamt einschließlich Metadaten). Keine Ordner, Netzwerkpfade oder Verknüpfungen über Reparse Points. Empfangene Dateien liegen für das Einfügen im Windows-Temp-Verzeichnis unter RemoteHelp-… und können dort nach der Sitzung verbleiben. Während der Übertragung das Zielfenster nicht wechseln.

Protokoll- und Dateitests: dotnet run --project tests/Clipboard

## Ablauf

1. Einmalig Tailscale auf beiden PCs installieren und anmelden. Der Empfänger baut die Verbindung zum Helfer auf TCP-Port 48128 auf. Die Empfänger-App prüft den eingebetteten Fingerabdruck des Helferzertifikats. Danach Tailscale auf beiden Geräten trennen.
2. Beim Öffnen prüft Remote Help den lokalen Tailscale-Status und sucht auf GitHub nach einer neuen Version. Erst der Klick zum Starten der Hilfe aktiviert Tailscale.
3. Der Empfänger gibt seinen Hauptbildschirm, Maus und Tastatur per Klick auf »Hilfe starten« frei. Björn bestätigt die eingehende Anfrage am Helfer-PC.
4. Ein Klick ins Fernbild aktiviert die Tastatur. Eine Anzeige zeigt, wohin Eingaben gehen. Beim Fokuswechsel endet die Weiterleitung. Mausbewegungen, Links- und Rechtsklick, Doppelklick, Ziehen und Scrollen werden im Bild übertragen.
5. Beide Seiten können die Sitzung beenden. Das minimierbare Freigabefenster ist über die Taskleiste erreichbar. Der Stoppbereich ist für Fernklicks gesperrt. Jede neue Sitzung braucht eine neue Freigabe.

## Einrichtung beim Empfänger

Björn erstellt einen kurzlebigen, einmal verwendbaren Tailscale Auth Key mit eigenem Geräte-Tag. Der Einrichtungsassistent übergibt den Schlüssel über eine kurzlebige Windows-Pipe an Tailscale. Die echte Ersteinrichtung mit einem getaggten Gerät ist noch zu testen. Vorher die effektiven Zugriffsregeln einschließlich allgemeiner Freigaben prüfen und den Zugriff des Tags auf den Helfer-PC ZIRRO über TCP 48128 beschränken. Den Schlüssel ausschließlich bei der Einrichtung verwenden und aus Dateien, Logs, Git und Prozessargumenten heraushalten. Die Freigabe jeder einzelnen Sitzung durch den Empfänger bleibt erforderlich.

## Versionen und Updates

Die Version steht in src/RemoteHelp.App/RemoteHelp.App.csproj. Vor jedem Release die Versionsnummer erhöhen und Publish.ps1 unter demselben Windows-Benutzer starten. Die beiden Zertifikate im Benutzerzertifikatsspeicher für Fernhilfe und Updates müssen erhalten bleiben. Ein Schlüsselwechsel erfordert die manuelle Verteilung neuer EXE-Dateien.

Beide EXE-Dateien und die zwei zugehörigen JSON-Dateien aus dist/vVERSION als gemeinsames GitHub-Release veröffentlichen. Die Programme prüfen beim Start die signierten Metadaten unter releases/latest/download. Ein Klick installiert die neue Version außerhalb einer Sitzung. Die App prüft die SHA-256-Summe vor dem Austausch und legt die vorherige EXE im Programmordner mit Endung .previous ab. Die Signatur betrifft die Update-Metadaten. Beim ersten Download die veröffentlichten Prüfsummen vergleichen.

## Tailscale nur während der Hilfe

Kein Cloudflare, eigener Server oder zusätzlicher TURN-Dienst. Tailscale kann eigene Vermittlungsserver nutzen. Der Windows-Dienst darf installiert und im Hintergrund aktiv bleiben. Entscheidend ist der getrennte Netzwerkstatus außerhalb der Hilfe.

- Vor dem Verbindungsversuch den lokalen Status mit „tailscale status --json“ prüfen. Bei unklarem Status abbrechen. Bei Bedarf „tailscale up“ ausführen und Bereitschaft prüfen. Erforderliche Anmeldung oder fehlende Rechte verständlich anzeigen.
- Bei Ablehnung, Abbruch, Zeitüberschreitung, Sitzungsende, Verbindungsverlust oder Schließen die eigene Verbindung mit „tailscale down“ trennen und den Status prüfen. Fehler sichtbar melden. Bereits vorher aktive Tailscale-Verbindungen unverändert lassen und darauf hinweisen.
- Einen lokalen Hilfsprozess für die Dauer der Sitzung vorsehen, der bei Absturz der App die Trennung übernimmt. Nach Stromausfall kann die Verbindung beim Neustart bestehen bleiben. Neustartverhalten prüfen und dokumentieren.

## Entwicklung und Tests mit einem Rechner

1. **Rechner prüfen** – Windows-Edition, Virtualisierung, CPU, freien Arbeitsspeicher, Plattenplatz und vorhandene VM-Software prüfen. Danach Hyper-V, VMware Workstation oder VirtualBox auswählen und Windows-Lizenz oder Evaluierung für die VM klären.
2. **Testumgebung einrichten** – Der physische PC übernimmt die Helferrolle. Eine dauerhafte Windows-11-VM erhält Hilfe. Richtwerte sind 4 virtuelle Kerne, 8 GB RAM, 80 GB dynamischer Speicher und 1920 × 1080 Pixel. Ein privates virtuelles Netzwerk verbindet Host und VM. NAT ermöglicht Internetzugriff. Nach der Grundeinrichtung einen Sicherungspunkt anlegen.
3. **Entwicklungsmodus** – Nur in Entwicklungsbuilds direkt über das private virtuelle Netzwerk verbinden. Zertifikatsprüfung und Sitzungsfreigabe bleiben aktiv. Bildschirm, Maus, Tastatur und Vollbild bei verschiedenen Auflösungen und Skalierungen prüfen. Verzögerung und Verbindungsabbrüche simulieren.
4. **Produktivmodus** – Host und VM als separate Tailscale-Geräte anmelden. Ohne lokalen Direktmodus die automatische Verbindung und Trennung mit normalen Benutzerrechten prüfen. Beide Startreihenfolgen, Ablehnung, Abbruch, Absturz und Neustart testen. Nach jeder Sitzung auf beiden Seiten den Netzwerkstatus kontrollieren. Bei einem mehrstündigen Test Bildverzögerung, CPU- und RAM-Verbrauch sowie Verbindungsabbrüche erfassen.
5. **Abschlusstest** – Die VM teilt sich den Internetanschluss mit dem Host. Deshalb mit der anderen Person über Vodafone DSL und Telekom DSL erneut testen. Verbindungsart (direkt oder Tailscale-Relay), Latenz, Bildqualität und Stabilität über mehrere Stunden prüfen.

## Technische Umsetzung und Etappen

Ein C#-Projekt mit .NET 10 und WPF, zwei Startmodi und gemeinsamer Protokollbibliothek. Getrennte Startverknüpfungen vereinfachen die Bedienung.

1. **Bildübertragung** – Der Hauptbildschirm wird über GDI mit bis zu 1920 × 1080 Pixeln und rund 15 Abtastungen pro Sekunde erfasst. Nach dem Startbild folgt pro Änderung ein Bildausschnitt. Kleine Ausschnitte übertragen wir als PNG, größere als JPEG. Bei Stillstand bestätigt die Gegenseite nur das Lebenszeichen. Beide Programme müssen dieselbe Protokollversion verwenden.
2. **Verbindung** – Zuerst im privaten VM-Netz testen, danach über Tailscale. TCP mit SslStream und gegenseitiger Zertifikatsprüfung. Fingerabdrücke bei der Einrichtung telefonisch abgleichen. Nur an die vorgesehene Netzwerkschnittstelle binden. Nachrichten nach Typ und Länge begrenzen. Vor Freigabe weder Bilder senden noch Eingaben annehmen.
3. **Maussteuerung** – Position relativ zum dargestellten Bild zwischen 0 und 1 übertragen. Leere Ränder ignorieren. Auf physische Pixel des gewählten Monitors umrechnen und mit SendInput ausführen. Bewegungen zusammenfassen, Reihenfolge der Tastenereignisse erhalten. Nur definierte Mausaktionen zulassen.
4. **Tastatur** – Nur Eingaben im fokussierten Fernbild verarbeiten. Text einschließlich Umlauten und AltGr-Zeichen als Unicode übertragen. Für Navigation, Funktionstasten und Kombinationen wie Strg+A oder Strg+Z Tastendrücke und Loslassen getrennt über SendInput abbilden. Doppelte Texteingaben vermeiden. Keine Tasten protokollieren. Bei Fokusverlust alle vom Helfer gehaltenen Tasten auf dem Zielgerät freigeben.
5. **Sitzungsende** – Bei Stopp, ausbleibendem Lebenszeichen, Bildausfall, Bildschirmsperre oder Monitorwechsel Eingaben sperren, alle vom Helfer gehaltenen Maus- und Tastaturtasten freigeben, Aufnahme schließen und Verbindung trennen. Keine Bildaufzeichnung. Keine automatische Wiederaufnahme.
6. **Praxistest** – Zwei PCs in verschiedenen Netzen. Bei 100 %, 125 % und 150 % Skalierung Ecken anklicken, Fenster ziehen und scrollen. Verbindung während des Ziehens und bei gedrückter Strg-Taste trennen. Umlaute, ß, @, Pfeiltasten und Strg+Z testen. Nach Fokuswechsel prüfen, dass lokale Eingaben lokal bleiben und keine Taste hängen bleibt. Unbekannte Gegenstelle und abgelehnte Anfrage testen. Prüfen, dass vor Zustimmung und nach Stopp keine Bilder oder Eingaben durchkommen.
7. **Auslieferung** – Eigenständig lauffähige Windows-x64-Version und kurze Anleitung für beide Personen. Tailscale bleibt eine separate Installation.

## Grenzen und Entscheidungen

Die App läuft mit normalen Benutzerrechten. Erhöhte Programme und UAC-Dialoge können lokale Bedienung erfordern. Wer die Maus steuern kann, kann auch Dateien löschen oder die Bildschirmtastatur öffnen. Die Person sollte während der Sitzung anwesend bleiben.

Zunächst die Verzögerung und Bandbreite bei typischen Hilfsaufgaben messen. Bei störender Verzögerung Auflösung und JPEG-Qualität anpassen und bei Bedarf H.264 prüfen.

## Referenzen

- [Microsoft – Bildschirmaufnahme](https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/screen-capture)
- [Microsoft – SendInput und Berechtigungsgrenzen](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput)
- [Tailscale – Gerätefreigabe](https://tailscale.com/kb/1084/sharing)
- [Tailscale – Kommandozeile](https://tailscale.com/docs/reference/tailscale-cli)
