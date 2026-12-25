# Artefakt- und Reliktsuche

In Perpetuum gibt es zwei unterschiedliche Erkundungsaktivitäten: Artefakte, die mit einem Geoscanner gefunden werden und an einen Charakter gebunden sind, sowie sichtbare Relikte, die in Zonen erscheinen und von Spielern in der Nähe beansprucht werden können. Die konkreten Artefakt- und Relikttypen, Beute und Spawnkonfiguration hängen von den aktuellen Spieldaten ab.

## Artefakte scannen

Ein Artefakt gehört zu einem Charakter auf einer bestimmten Zone. Beim Scannen werden bei Bedarf persistente Artefakte für diesen Charakter erzeugt, und zwar aus den für die Zone konfigurierten Artefakttypen. Manche Missionen erzeugen außerdem temporäre Artefakte für ein aktives Ziel in dessen Zielzone.

Die Artefakt-Scanladung und der ausgerüstete Geoscanner bestimmen die effektive Scanreichweite; Robotermodifikatoren können sie beeinflussen. Die Scanpräzision bestimmt, wie genau die geschätzte Position eines Artefakts gemeldet wird. Ein Scan meldet Artefakte innerhalb der Reichweite, aber ein entferntes Ergebnis ist nur eine Schätzung. Bewege dich dorthin und scanne erneut. Sobald das Artefakt nahe genug ist, löst der Scan es aus und verbraucht es; anschließend wird an seiner Position ein Beutecontainer erstellt.

Für manche Artefakttypen ist eine NPC-Präsenz konfiguriert. Beim Auflösen eines solchen Artefakts können feindliche NPCs erscheinen und den entdeckenden Spieler angreifen. Stelle dich daher auf einen Kampf ein. Die Artefaktbeute wird aus einer typspezifischen Tabelle mit Wahrscheinlichkeits- und Mengenwürfen ausgewählt. Die Tabelle kann auch eine Mindestanzahl erzeugter Beuteposten festlegen. Ein bestimmter Gegenstand ist nicht garantiert. Für mögliche Beute eines bestimmten Artefakttyps nutze die strukturierten Gegenstandsherkunftsdaten.

## Reliktsuche

Relikte sind sichtbare Zonenobjekte mit Leuchtstrahlen und stehen Spielern in der Nähe offen. Erreicht ein Spieler die Interaktionsreichweite, wird das Relikt verbraucht und die Beute in einem Container ausgegeben; jedes Relikt kann nur von einem Spieler beansprucht werden.

Die Zonendaten legen Reliktkapazität, Respawn-Intervall und gewichtete Relikttypen fest. Ein Relikttyp kann eine konfigurierte Position oder eine gültige zufällige begehbare Position verwenden. Der Server variiert das konfigurierte Intervall zufällig; es gibt daher weder einen universellen Reliktstandort noch einen garantierten globalen Respawn-Timer. Ein gewöhnliches Relikt kann in der aktuellen Serverimplementierung bis zu drei Tage bestehen; ein SAP-Relikt an einem Außenposten höchstens zwölf Stunden.

Reliktbeute stammt aus einer typspezifischen Tabelle mit Wahrscheinlichkeits- und Mengenwürfen. Mögliche Gegenstände sind in den strukturierten Gegenstandsherkunftsdaten aufgeführt; ein Tabelleneintrag garantiert nicht, dass jeder Gegenstand in jedem Relikt erscheint. Aktuelle Reliktpositionen und Verfügbarkeit sind Live-Zonendaten und nicht Teil dieser statischen Wissensquelle.
