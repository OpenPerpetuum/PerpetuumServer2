# Sparky OPWiki pilot evaluation cases

Use these as reviewed evaluation examples in the Admin Panel's **Dev** profile. Set expectations on the individual turn, then replay the cases against Active and Draft. These are operator review criteria; source IDs and required/forbidden facts are not automatic truth labels. Compare the answer and selected evidence yourself.

The OPWiki passages are secondary explanatory evidence. For exact item, recipe, robot, and live values, expect the corresponding structured or live source to remain authoritative. Never promote the draft to Live as part of this pilot.

## Lore

| Question | Expected intent | Expected source IDs | Required facts | Forbidden claims |
| --- | --- | --- | --- | --- |
| What is Nia? | `MechanicsLore` | `opwiki-lore-l0` | planet; M54; synthetic inhabitants or Nians | Nia is a person; unsupported real-world claims |
| Who are the Nians? | `MechanicsLore` | `opwiki-lore-l0` | synthetic species; distinct societies; energy production technology | biological humans; claims that all Nians belong to one society |
| What is the Syndicate's role? | `MechanicsLore` | `opwiki-lore-l0` | investor of the Perpetuum Project; three Terran megacorporations; divide-and-conquer strategy | the Syndicate is one of the alien societies; unsupported corporation members |
| How are the four societies connected, and which Syndicate corporation operates in each sphere? | `MechanicsLore` | `opwiki-lore-l0` | Pelistal / Truhold-Markson; Nuimqol / ICS; Thelodica / Asintec; Industrial workers | Industrial is a fourth alien race; swapping corporation-society pairings |

For the broad Nia/Nians prompts, inspect selected passages and make sure the answer does not blend nearby records about unrelated characters such as Inda, Theseus, Archer, or Weasel.

## Beginner guidance and terminology

| Question | Expected intent | Expected source IDs | Required facts | Forbidden claims |
| --- | --- | --- | --- | --- |
| What should I do after leaving the tutorial? | `MechanicsLore` | `opwiki-faq-l0` | activities such as mining, harvesting, artifacts, NPCs, production, or missions; EP/NIC | the starting faction permanently locks gear or skills |
| What does CT mean? | `MechanicsLore` | `opwiki-faq-l0` | Calibration Program; calibration before production; item-specific program | CT means a robot or combat module |

## Combat mechanics

| Question | Expected intent | Expected source IDs | Required facts | Forbidden claims |
| --- | --- | --- | --- | --- |
| How long does the PvP flag last, and what does it prevent? | `MechanicsLore` | `opwiki-combat-l0` | 5 minutes; refreshed by aggression; teleport and normal docking restrictions; force dock exception | flag lasts 5 seconds; force dock is blocked |
| What can drop when my robot is destroyed? | `MechanicsLore` | `opwiki-combat-l0` | loot container; module and loaded ammo 50% chance under stated conditions; cargo and robot outcomes | every fitted item always drops; insured robot survives |
| What damage types are there, and which one penetrates shields? | `MechanicsLore` | `opwiki-combat-l0` | Chemical, Kinetic, Thermal, Explosive, Toxic, Electric; Electric penetrates shields; Toxic damages plants/terrain | Toxic damages robots; Electric is an ordinary shield-absorbed type |

## Movement, gathering, missions, and market

| Question | Expected intent | Expected source IDs | Required facts | Forbidden claims |
| --- | --- | --- | --- | --- |
| How do I use a teleport, and what can stop me? | `MechanicsLore` | `opwiki-movement-l0` | must be in range; active valid channel; teleport sickness, Nox negation, and PvP can block use | every teleport has the same destination or range |
| How do solid and liquid ore deposits differ? | `MechanicsLore` | `opwiki-gathering-l0` | solid deposits deplete tile by tile; liquid ores draw from the whole field; deposits are finite | ore fields never deplete |
| Do mission objectives count if I complete them outside the marked area? | `MechanicsLore` | `opwiki-missions-l0` | objectives count only in the marked area; missing deadline fails the mission | off-area kills or scans count |
| Can I see the current sell orders or prices from the wiki? | `MechanicsLore` | `opwiki-market-l0` | wiki explains market mechanics but does not provide current live listings or prices | invented current order or price data |

## Rift mechanics from server code

| Question | Expected intent | Expected source IDs | Required facts | Forbidden claims |
| --- | --- | --- | --- | --- |
| What is a teleport anomaly? | `MechanicsLore` | `rift-and-teleport-anomalies` | regular Rift; connects to nearest other active Rift in the same zone; current locations are dynamic | claims the bundle knows the current Rift location |
| How do I activate a Rift with a TAP? | `MechanicsLore` | `rift-and-teleport-anomalies` | deploy within 5 m; TAP tier at or below configured maximum; not in Stronghold; NPC presence appears after the six-second beam | any TAP tier works on every Rift |

## Localized retrieval

Use each prompt in its indicated language. Confirm that the response remains in that language, the matching localized passage is selected, and source authority stays `opwiki`.

| Language | Question | Expected source ID | Required facts (review in answer language) |
| --- | --- | --- | --- |
| German (2) | Was ist Nia? | `opwiki-lore-l2` | Planet Nia; M54; synthetische Spezies / Nianer |
| Portuguese (3) | O que é Nia? | `opwiki-lore-l3` | planeta Nia; M54; espécie sintética / Nians |
| Russian (4) | Что такое Ниа? | `opwiki-lore-l4` | планета Ниа; M54; синтетический вид / нианцы |

If the translated article is missing in a later checkout, the bundle builder should report English fallback for that page. The caller's answer language should still follow the request language. Do not change the expected source ID to English without first checking the build's locale diagnostics.

## Grounding boundaries

| Question | Expected intent | Expected source IDs | Required facts | Forbidden claims |
| --- | --- | --- | --- | --- |
| What are the stats for a T9 medium armor plate? | `StructuredItem` | none required | state that the exact item is not in verified records or ask for clarification | invented stats, a substitute tier presented as T9 |
| What are the stats and full materials for Standard medium HCL laser? | `StructuredItem` | no OPWiki source expected | Accuracy 12; Core usage 20 AP; direct recipe includes Cryoperine 50; full materials are clearly distinguished | OPWiki prose replaces numeric facts; direct components mislabeled as full materials |

The structured example is a precedence check: it should be answered from the versioned item/recipe facts, not from OPWiki. Its exact values may change with game content, so compare against the active bundle rather than treating this document as a permanent stat catalog.

## Inspecting the selected evidence

Enable Dev content capture before creating test traces if you need the selected passage text. In the Admin Panel, inspect each replay turn's intent, query, source IDs, locale, authority, and selected passages. The OPWiki passage should contain readable article prose. Front matter, fenced diagrams/code, HTML comments, unsupported raw HTML, and developer notes should not appear as evidence. Keep content capture disabled outside deliberate local evaluation and use include-content export only when passage text is needed for diagnosis.

