# Vendored: Open SubSpace ship kit

These files are copied unchanged from `tools/ship-kit` in
`subspace-foundation/oss-client`, at commit
`e7b03b1532be57b3c9b1d7997675648e85bb6056`. The ship service uses them for
Tripo ships (`ships/tripo_ship.py`):

- `providers/tripo.py` and `providers/__init__.py` ask Tripo for a model;
- `prompts.py` frames the pilot's words for it;
- `shipkit.py` and `shipsheet.py` render the model into the ship sheet with
  Blender.

## Licence

Copyright (c) 2026 The Open SubSpace contributors.

These files are licensed under the GNU General Public License, version 2 or
(at your option) any later version (`SPDX-License-Identifier:
GPL-2.0-or-later`), as is oss-client, where they come from. The licence's
full text is in [`COPYING`](COPYING), copied from oss-client's `LICENSE`.
The notice is kept here, not in the files, so they stay byte-for-byte the
upstream ones (the hashes below cover the upstream bytes).

## Updating them

Don't edit them here. Change them in oss-client, then copy them again and
update the commit above and the hashes below. `test_tripo_ship.py` checks
these hashes.

| File | SHA-256 |
|---|---|
| `providers/__init__.py` | `9de6e38a051bf059bc19a4d3916e7ee798a4d00211586c17b75838cca928e4ac` |
| `providers/tripo.py` | `55b3118fba32901e4bc91dfd75289544d7410c6a3fb56699071e872d2da0c8cb` |
| `prompts.py` | `7993f575f1922e59d5bb748277f6edc2b0229caa6554241222867ecfb27290d7` |
| `shipkit.py` | `6bc30b5529123e2218775ed6e060673b3a7649accc59a368cd8fc633388f7298` |
| `shipsheet.py` | `f222037c2a688013b494be1587e7731b6b6962f7e69902898e20a6195a465562` |

The two empty `__init__.py` files (`vendor/` and `vendor/ship_kit/`) are this
repository's own: they make the folder importable.
