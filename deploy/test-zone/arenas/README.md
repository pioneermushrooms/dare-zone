# Wormhole's arenas

`deploy/deploy-test-zone.sh` installs each `<name>/` folder here as the test zone's
`arenas/<name>/`: its top-level files (`arena.conf` and the map it names), not its subfolders
and not `*.md`, so a README stays here. Arenas can also come from another folder, named by
`TEST_ZONE_EXTRA_ARENAS`, installed the same way. Before replacing an arena the zone already
has, the install says which of its files it replaces and where it backed them up. See
`deploy/README.md`, "Arenas".

## `race`: the Witch Doom race map

**Witch Doom race map and tileset by ZiGNoTZaG** ([zignotzag.net](http://zignotzag.net)).

[`race/`](race/) is Wormhole's race arena: `race.lvl` (the map, with the Witch Doom tileset
embedded) and `arena.conf` (no weapons, top speed, spawn in the hub). Its README gives the
credit, how the map was rebuilt from ZiGNoTZaG's render, and what the arena sets. The render,
the tileset and the scripts that made `race.lvl` and the Time Trial courses are in
[`../race-source/`](../race-source/), outside this folder so the deploy does not install them.
