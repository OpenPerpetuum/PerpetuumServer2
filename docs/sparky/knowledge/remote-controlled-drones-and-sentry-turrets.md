# Player-deployed drones and Sentry Turrets

This source covers player-deployed combat, support, industrial, and Hunter drones, plus Sentry Turrets. These are remote-controlled deployables. Hostile NPC drones and mining or harvesting turrets are separate topics and are not covered here.

## Shared remote-controller rules

A remote controller deploys the unit referenced by its loaded drone or turret ammunition. Each controller has its own bandwidth limit, operational range, and deployment lifetime. A deployment is associated with its command robot and consumes bandwidth according to the deployed unit's bandwidth usage. Exact limits depend on the fitted controller and the loaded unit; use their item facts for numeric values.

For each active remote controller, a remote command translator applies effects to that controller's active units, using that controller's operational range as the effect radius. These effects include configurable combat, durability, repair, mining, and harvesting modifiers, and can transmit a retreat command. A retreat command is not the same as a recall action for every unit type: the unit's behavior determines how it responds.

When a deployable is scooped, the server creates its packed item only if a packed-unit definition is configured and the command robot's cargo has enough capacity. Mobile drones generally move back toward their home position before scooping. A Sentry Turret is stationary and can only be scooped after it is already within guard range.

## Combat drones

Combat drones are deployed by Tactical or Assault Remote Controllers. They use the command robot's primary locked target rather than independently choosing a combat target. They attack while that primary lock remains valid, and return toward the command robot when it is lost. A retreat command makes them stop combat behavior, move back toward the command robot, and scoop when they reach guard range and the packed unit fits in cargo.

## Support drones

Support drones are deployed by a Support Remote Controller and use a specialized support-drone entity. They share the combat drone's guard, target, and retreat control flow. The support controller has modifiers for remote-repair amount and cycle time, along with durability and mobility modifiers. Which repair or transfer actions a particular support drone can perform depends on its active modules; do not assume every support drone has the same capabilities.

## Industrial drones

Industrial drones are deployed by an Industrial Remote Controller. They work on terrain targets, using remote-controlled drilling modules to extract minerals or remote-controlled harvester modules to harvest plants, depending on their fitted modules. They move to a position where those modules can work, and a retreat command makes them stop work, return toward the command robot, and scoop when they reach guard range and cargo permits.

An industrial drone ejects its carried stackable cargo into a loot container periodically while deployed, and ejects remaining cargo when removed from the zone. The amount and type of gathered materials depend on the target, module, and current game data.

## Hunter drones

Hunter drones are autonomous and do not need the command robot to lock their target. The PvE variant seeks Niani NPCs; the PvP variant seeks players that the server considers hostile to the owner. They scan for visible qualifying targets, approach one, and trigger a self-destruct attack at close range.

A retreat command is honored while a Hunter drone is patrolling or approaching. Once its self-destruct countdown is armed, retreat is ignored and the countdown cannot be cancelled. The PvE and PvP variants have distinct target rules, so do not describe either one as attacking every nearby unit.

## Sentry Turrets

Sentry Turrets are deployed by an Engineering Remote Controller and remain stationary. Unlike mobile drones, they do not return by pathing toward the command robot. They fight using their own stationary target-selection logic: the command robot's valid primary target has priority, otherwise the turret uses a hostile-or-closest selection strategy. They are killed if they move outside their operational range.

A retreat command makes a Sentry Turret stop its modules and clear its locks. It is scooped only when it is already within guard range of the command robot and the packed turret fits in cargo. The Engineering Remote Controller applies turret amplification modifiers; these are distinct from drone amplification modifiers.

## Numeric facts and comparisons

This source explains behavior, not per-definition statistics. The current structured catalog does not yet provide complete deployed-drone and Sentry Turret records. Do not invent damage per second, bandwidth cost, operational range, lifetime, or other numeric values from these general rules. Those questions need a dedicated structured export of the selected unit and controller; until that is available, say the local records do not contain the numeric facts.
