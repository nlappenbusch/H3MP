# Bestandsliste: Was synchronisiert H3MP bei Waffen – und was fehlt?

Grundlage: `src/tracking/TrackedItem.cs` im H3MP-Fork (`nlappenbusch/H3MP`, Branch `feature/rotwieners-support`, v1.14.5),
Funktionen `Update<Typ>()` / `UpdateGiven<Typ>(byte[])`, sowie die Felder der Spielklassen aus
`Assembly-CSharp.dll` (per Mono.Cecil ausgelesen, Stand Dezember 2026).

Allgemein synct H3MP für **jede** Waffe: Position/Rotation, wer sie hält, Schüsse (Mündungsfeuer, Projektil, Sound),
Magazin/Clip/Speedloader rein/raus inkl. Patronen, Patronen in den Kammern, Aufsätze.
H3MP synct **keine** Stellungen beweglicher Teile, außer den unten genannten Ausnahmen.

Legende WeaponSync-Spalte (H3MP Weapon Sync ab 0.2.0): **M** = Bewegungsteile-Spiegel (sichtbare Stellung aller beweglichen Teile, alle Waffen),
**L** = zusätzlich Spiel-Logik-Zustand (damit die Waffe auch richtig funktioniert, wenn sie danach jemand anderes greift).

| Waffentyp (Spielklasse) | Was H3MP schon synct | Was fehlt | WeaponSync 0.2.0 |
|---|---|---|---|
| **Revolver** (`Revolver`) | aktuelle Kammer, Patronen je Kammer | Trommel aus-/eingeklappt (`m_isCylinderArmLocked`, `CylinderArmRot`), Hahn gespannt (`m_isHammerLocked`, `m_hammerCurrentRot`), Abzugstellung, Trommel-Entriegelung, Auswerferstange, Haltelatch | **M + L**: Trommel offen/zu inkl. Klappwinkel, Hahn + Hahnstellung, Kammer-Zugänglichkeit, Klick-Sounds |
| **Single-Action-Revolver** (`SingleActionRevolver`) | Kammer, Hahn gespannt, Patronen | Ladeklappe offen (`m_isStateToggled`), Hahn halb gespannt (`m_hammerCockLerp`), Abzug, Trommel-Drehung beim Laden | **M** (Ladeklappe, Hahn, Abzug sichtbar) |
| **Pistole** (`Handgun`) | Feuerwahl (`FireSelectorModeIndex`), Burst-Zähler, Hahn gespannt, Patrone im Lauf | Sicherung (`m_isSafetyEngaged`), Schlitten von Hand gezogen (`HandgunSlide.m_slideZ_current`), Schlittenfang oben (`IsSlideLockUp`), Slide-Lock-Mechanismus, Magazinknopf gedrückt, Abzug, Kipplauf, Entspannhebel | **M + L**: Sicherung, Schlittenfang, Slide-Lock, Schlitten von Hand halten/ziehen, Magazinknopf, Sounds |
| **Closed-Bolt-Gewehr/MP** (`ClosedBoltWeapon`: AR-15, AK, MP5 …) | Feuerwahl, Burst, Hahn, Patrone im Lauf | Verschluss gefangen/offen (`ClosedBolt.m_isBoltLocked`), Verschluss/Ladehebel von Hand gezogen (`m_boltZ_current`, `ClosedBoltHandle.m_posZ_current`), Ladehebel-Drehung/HK-Einrastung (`m_currentRot`, `m_isAtLockAngle`), Magazinknopf, Abzug, Verschlussfang-Anzeige | **M + L**: Verschlussfang, Verschluss und Ladehebel von Hand, Ladehebel einrasten (HK-Slap), Magazinknopf |
| **Repetierer** (`BoltActionRifle`) | Feuerwahl/Sicherung, Hahn, Patrone, Kammerstengel-Zustand (vorne/mitte/hinten) und -Drehung (oben/mitte/unten) als Enum | tatsächliche Stellung des Kammerstengels (`BoltActionHandleRoot`/`BoltActionHandle`), Magazinknopf, Abzug | **M** (Kammerstengel sichtbar an der echten Position) |
| **Pump-/Halbauto-Flinte** (`TubeFedShotgun`) | Sicherung, Hahn, Patrone, Verschluss-/Pumpen-Stellung als Enum | genaue Pumpenstellung, Modus Pump/Auto (`Mode`), Verschlussfang, Zubringer (`m_curCarrierRot`) | **M** (Pumpe, Verschluss, Zubringer sichtbar) |
| **Open-Bolt** (`OpenBoltReceiver`: MG, Sten …) | Feuerwahl, Burst, Patrone | Verschluss gespannt/vorne (`OpenBoltReceiverBolt.m_boltZ_current`), Ladehebel (`OpenBoltChargingHandle`), Sicherungsraste, Abzug | **M** |
| **Unterhebel** (`LeverActionFirearm`) | Patrone(n), Hahn(e) | Hebelstellung (`m_curLeverRot`, `m_curLeverPos`), Hebel-Lock | **M** |
| **Kipplauf/Doppelflinte** (`BreakActionWeapon`) | Patronen je Lauf, Hähne | abgeknickt/geschlossen (`m_isLatched`), Verriegelungshebel (`m_latchRot`), Auswerfer | **M** |
| **Derringer** (`Derringer`) | Hahn, Scharnierzustand, Patronen | Scharnierwinkel (`m_hingeLerp`) | **M** |
| **Revolver-Flinte** (`RevolvingShotgun`) | Kammer, Trommel geladen, Patronen | Hahn, Feuerwahl | **M** |
| **Leuchtpistole / Steinschloss / Raketenwerfer u. a.** | jeweils Hahn/Scharnier/Treibladung | Klappen, Visiere, Hebel | **M** |

## Was WeaponSync technisch macht

* **Bewegungsteile-Spiegel (alle Feuerwaffen):** Beim Spieler, der die Waffe kontrolliert, werden alle Transforms
  gesammelt, die die Skripte der Waffe referenzieren (Hahn, Abzug, Trommelarm, Sicherungshebel, Feuerwahlhebel,
  Auswerfer, Klappen …) plus die beweglichen Unterobjekte (Schlitten, Verschluss, Ladehebel, Trommel, Pumpe …).
  Geänderte Stellungen gehen bis zu 20×/s per H3MP-Custom-Paket (`H3VR_WS`) raus und werden bei allen anderen weich
  nachgeführt. Zuordnung über einen Hash des Pfads im Waffen-Prefab.
* **Logik-Zustand (Revolver, Pistole, Closed-Bolt):** setzt die Spielfelder direkt (ohne Seiteneffekte wie
  Auswerfen oder Durchladen), damit die Waffe konsistent ist, wenn sie danach jemand anderes greift.
* **Schlitten/Verschluss von Hand:** Während der Kontrolleur den Schlitten/Verschluss hält oder er gefangen ist,
  wird die Feder-Physik der fremden Kopie angehalten und das Teil an die Position des Kontrolleurs gestellt.
  Sonst läuft die normale Spielphysik – Schüsse lassen den Schlitten also weiter wie gewohnt repetieren.

## Noch offen (nächste Versionen)

* Logik-Layer für Repetierer, Flinte, Open-Bolt, Unterhebel, Kipplauf (derzeit nur sichtbar gespiegelt).
* Pistolen-Entspannhebel / Kipplauf-Animation beim Halten.
* Aufsätze mit eigenen beweglichen Teilen (z. B. Klappvisiere, Zweibein) – Aufsätze sind eigene H3MP-Objekte und
  werden vom Zustands-Sync bewusst ausgelassen; die Abstürze beim Abnehmen (`OnDetach`) behebt der Aufsatz-Teil desselben Mods.
