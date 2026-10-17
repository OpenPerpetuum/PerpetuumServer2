# Seasons and objectives

Seasons award points for configured in-game activities and objectives. A season has its own start and end times, scoring mode, activity rates, objectives, point tiers, and leaderboard reward rules. Those values can differ between seasons. Current-season facts can provide its setup and live public standings; archived final records provide the season name, end date, and final public standings, but may not retain the full scoring setup.

## Activity scoring

Each configured activity type has a points-per-unit rate and unit scale. The server converts a recorded activity amount through that rate to get its base points. Only activity types with a configured rate contribute to season scoring or matching objective progress.

The season scoring mode controls how those base points affect a participant's total:

- **ActivityAndGlobal:** base points are added directly to the season total and can count toward point tiers, in addition to contributing to matching objective progress.
- **ObjectivesOnly:** base points contribute to matching objective progress, but are not added directly to the season total. Completing an objective can award its configured bonus points, which do count toward the total and point tiers.

An objective matches the configured activity type and may also be limited to a particular target definition. Objective progress uses the activity's calculated base points. A completed objective awards its bonus once for its progress period: daily objectives can complete again on a later UTC day, while a non-daily objective is completed once for the season.

## Daily objectives

Daily objective progress resets by UTC date. If a season configures a daily-objective limit, the server selects that many objectives from the season's daily objectives for each UTC day. The selection is stable for that season and date, so participants share the same daily pool. If the configured limit is at least the number of daily objectives, all of them are selected. The selected pool is announced in the Seasons Info channel.

Daily objectives earn their configured bonus points on completion. A daily objective may also grant its configured package or one item selected from its configured equipment set. Objective names, descriptions, activity types, targets, and bonus values are season-specific.

## Point tiers and final standings

Point tiers have configured point thresholds. Reaching an unclaimed tier can award its configured package or one item selected from its configured equipment set. At season end, configured leaderboard rank ranges can award a package or a selected item from an equipment set.

The mechanics summary does not identify reward contents. Ask about a particular season's reward items only when a data source explicitly provides those contents. Current season facts and public standings, and archived final standings when available, come from season records rather than this general rules summary.
