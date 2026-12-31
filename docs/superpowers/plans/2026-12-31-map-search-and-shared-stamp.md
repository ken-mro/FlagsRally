# Map search and stamping at a shared place: implementation plan

**Goal:** Search the map, stamp at a shared or found place within 50 m, and see an arrival's details on the map.

**Spec:** `docs/superpowers/specs/2026-12-31-map-search-and-shared-stamp-design.md`

**Execution:** in one session, one commit per task, tests first for logic without UI.

## Constraints

- Recording needs `CheckInRange.IsWithin`; simulated locations, the 5 free stamps and pending stamps work as before.
- No new API key. A search text leaves the device only when the user asks to search the map.
- Strings in English and Japanese through `tools/add_strings.py`; no truncated app text, no localized `Placeholder`.
- Never stage `Repository/Constants.cs`.

## Tasks

1. **Arrival details on the map.** `ArrivalInfoPopupViewModel(ArrivalLocation, bool offersMap = true)` with `OffersMap`; a Details button on an arrival's card; Delete goes through `DeleteOrResetPinAsync`.
2. **Stamp at a shared place.** `LocationPageViewModel.GetCurrentLocationAsync` accepts a selected `SharedPlacePin`: location and 50 m check first (too far: distance and directions), then the check-in spot's flow at the pin's position. The mark goes once recorded or kept as pending.
3. **Search the app's places.** `Helpers/PlaceSearch` (`Normalize`, `Find`) over `PlaceSearchEntry`; `LocationPageViewModel.Search.cs`; the search box above the filter chips and its results panel.
4. **Search other places.** `IPlaceFinder.FindAsync(text, near, radiusKm)`: MKLocalSearch on iOS, `Geocoder` on Android, the MAUI geocoder elsewhere. Results are marked with a `SharedPlacePin` captioned "Searched place".
5. **Changelog and verification** on the Android emulator and the iOS simulator, English and Japanese, normal and large text.

## Review focus

- Text changed while a map search is under way: the late answer must not replace the new results.
- A place on two boards: both are listed, each selecting its own pin.
- A blank text, or only spaces: no results and no request.
- No connection and no match get different messages.
- A pin hidden by the filter is shown again when picked.
