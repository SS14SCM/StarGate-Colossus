salvage-expedition-structure-examine = This is a [color=#B02E26]destruction[/color] objective
salvage-expedition-structure-remaining = {$count ->
    [one] {$count} structure remaining.
    *[other] {$count} structures remaining.
}

# Frontier: megafauna<targets (syndies and robots are not megafauna)
salvage-expedition-megafauna-remaining = {$count} targets remaining.

salvage-expedition-window-title = Planetary expeditions
scm-expedition-orbit = Orbital survey
scm-expedition-schematic = Drag to rotate • Approximate sites
scm-expedition-overview = All sites
scm-expedition-areas = Landing sites
scm-expedition-site = Site { $id }
scm-expedition-select = Select a landing site
scm-expedition-normal = Standard conditions
scm-expedition-empty = No missions available
scm-expedition-depart = Accept and depart
salvage-expedition-window-difficulty = Difficulty:
salvage-expedition-window-details = Details:
salvage-expedition-window-hostiles = Hostiles:
salvage-expedition-window-duration = Duration:
salvage-expedition-window-biome = Biome:
salvage-expedition-window-modifiers = Modifiers:
salvage-expedition-window-rewards = Rewards:
salvage-expedition-window-claimed = Claimed
salvage-expedition-window-claim = Claim

salvage-expedition-window-next = Offers refresh in
scm-expedition-recharging = FTL recharging

# Frontier: Expedition descriptions
salvage-expedition-desc-mining = Collect resources inside the area.
#  You will be taxed {$tax}% of the resources collected.
salvage-expedition-desc-structure = {$count ->
    [one] Destroy {$count} {$structure}.
    *[other] Destroy {$count} {MAKEPLURAL($structure)}.
}
salvage-expedition-desc-elimination = Kill a large and dangerous creature.
# End Frontier

salvage-expedition-type-Mining = Mining
salvage-expedition-type-Destruction = Destruction
salvage-expedition-type-Elimination = Elimination

salvage-expedition-difficulty-Minimal = Minimal
salvage-expedition-difficulty-Minor = Minor
salvage-expedition-difficulty-Moderate = Moderate
salvage-expedition-difficulty-Hazardous = Hazardous
salvage-expedition-difficulty-Extreme = Extreme
salvage-expedition-difficulty-ExtremePlus = Extreme+

# Runner
salvage-expedition-not-all-present = Not all salvagers are aboard the shuttle!

salvage-expedition-announcement-countdown-minutes = {$duration} minutes remaining to complete the expedition.
salvage-expedition-announcement-countdown-seconds = {$duration} seconds remaining to complete the expedition.
salvage-expedition-announcement-dungeon = Dungeon is located {$direction}.
salvage-expedition-completed = Expedition is completed.
salvage-expedition-reward-description = Mission completion reward

# Salvage biome mod
salvage-biome-mod-caves = Caves
salvage-biome-mod-grasslands = Grasslands
salvage-biome-mod-snow = Snow
salvage-biome-mod-lava = Lava

# Salvage mods
salvage-light-mod-daylight = Daylight
salvage-light-mod-evening = Evening
salvage-light-mod-night = Night time

salvage-temperature-mod-room-temperature = Room temperature
salvage-temperature-mod-hot = Hot
salvage-temperature-mod-high-temperature = High temperature
salvage-temperature-mod-extreme-heat = Extreme heat
salvage-temperature-mod-cold = Cold
salvage-temperature-mod-low-temperature = Low temperature
salvage-temperature-mod-extreme-cold = Extreme cold

salvage-air-mod-no-atmosphere = No atmosphere
salvage-air-mod-breathable-atmosphere = Breathable atmosphere
salvage-air-mod-dangerous-atmosphere = Dangerous atmosphere
salvage-air-mod-toxic-atmosphere = Toxic atmosphere
salvage-air-mod-volatile-atmosphere = Volatile atmosphere

salvage-dungeon-mod-lava-brig = Lava Brig
# Frontier: labs<Labs
salvage-dungeon-mod-snowy-labs = Snowy Labs
# Frontier: Experiment<Experiment Site
salvage-dungeon-mod-experiment = Experiment Site
# Frontier: Haunted<Haunted Cave
salvage-dungeon-mod-haunted = Haunted Cave
salvage-dungeon-mod-mineshaft = Mineshaft

scm-rescue-title = Expedition rescue
scm-rescue-empty = No active expeditions
scm-rescue-unknown = Crew status unknown
scm-rescue-summary = Conscious { $alive } of { $total }
scm-rescue-crew = Critical { $critical } · Dead { $dead } · No signal { $missing }
scm-rescue-time = Evacuation in { $time }
scm-rescue-return = The medical shuttle can return to the sector with everyone aboard while the expedition continues. Otherwise it returns automatically when the expedition ends.
scm-rescue-evacuate = Return to sector
scm-rescue-evacuated = Evacuated { $count }
scm-rescue-leaving = Medical shuttle { $ship } is preparing to return to the sector. The expedition continues.
scm-rescue-return-failed = Unable to start evacuation. Try again.
scm-rescue-assigned = Rescue assigned
scm-rescue-late = Insufficient time
scm-rescue-launch = Launch rescue
scm-rescue-incoming = Medical ship { $ship } is on its way.
scm-rescue-unavailable = Rescue unavailable. Check expedition status and landing clearance.
scm-rescue-en-route = Wait for the rescue ship to arrive.
scm-rescue-all = All planets
scm-rescue-far = Out of range
scm-rescue-approach = Move within 2,000 m of { $planet } to launch a rescue.
scm-rescue-biocode = Only medical center and Colossus personnel pass the rescue flight biometric check.
scm-rescue-passenger = Launch cancelled. Biometric check failed for { $name }.
