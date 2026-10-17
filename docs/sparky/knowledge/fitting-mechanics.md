# Robot fitting and ammunition operations

The server handles module placement, module movement between slots, and ammunition loading as separate operations. Their location and eligibility rules are different.

## Equipping and removing modules in a zone

In-zone equip and removal requests use a player-accessible container. If that container is attached to a field terminal, the player must be within field-terminal use range. The zone handler also rejects these operations while the player has a PvP effect, is in combat, or has an active module that is not idle. The container must be an allowed container for the player.

Equipping a module requires an available slot that accepts its module flags. A specialized slot only accepts a specialized module. The module must also be allowed on that robot, satisfy its extension requirements, be undamaged, and not violate a unique-category limit. The server checks CPU and power-grid capacity before and after fitting; a fit that exceeds either limit is rejected. Removing a module returns it to the selected container and the server checks the resulting fit.

## Moving fitted modules between slots

Moving a module from one slot to another is a separate docked-only operation. The robot must be single and unpacked, and the server checks that each moved module is valid for its destination slot. This operation does not use the in-zone container-based equip flow.

## Loading and moving ammunition

An ammoable module accepts ammunition only from its configured ammo category and holds no more than its ammo capacity. The in-zone load and unload commands use the robot's inventory: loading removes compatible ammunition from that inventory up to the module's capacity, and unloading returns the module's ammunition there. A container-based ammo equip operation is also available in a zone; it applies the PvP, combat, idle-module, container-access, and field-terminal range checks used by other container operations.

Moving ammunition between two fitted modules is a different, docked-only operation. Both modules must accept the ammunition type, and the amount must fit the target module's capacity.

These rules describe server eligibility, not whether a particular player's current robot has the required slots, inventory, extensions, or remaining CPU and power grid. They do not provide personalized loadout advice.
