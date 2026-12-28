# Hideout Flea Buyer 1.1.0 (SPT 5.0.1)

Adds a **BUY FROM FLEA** button to the hideout upgrade menu. It buys the items you still need at the lowest
flea market prices. Items that must be found in raid are never bought. This has been tested in-game and appears to have no issues.

## Build From Source
1. Needs the .NET 10 SDK. Double-click `build.bat`. It creates `HideoutFleaBuyer-1.1.0_SPT5.zip`.
2. Close the game and server, then extract that zip into your SPT folder. Both DLLs are needed.

## Installing
1. Extract `HideoutFleaBuyer-1.1.0_SPT5.zip`
2. Drag folder contents into your SPT directory.
3. Done

## How it buys
- Only what you lack, cheapest offers first, split over several offers if needed. Trader offers on the flea count too.
- Pays in roubles. Uses dollar or euro offers when they are cheaper and you hold that currency.
- Skips barters, packs, damaged items and offers you have not unlocked.
- Buys nothing if you are short of roubles or stash space, and tells you why.
- If some items are not on the flea, it buys the rest and lists what is missing.

Clicking the button shows each item, its price and the total. Nothing is bought until you confirm.

## Test on a backup profile first
Copy `SPT_Runtime/user/profiles` somewhere safe, then:
1. Open an upgrade that needs both found in raid and normal items. Note your roubles, click the button and cancel: nothing should change.
2. Click it again and confirm. Check that only the normal items arrived, and that the roubles spent match the message.
3. The button should now be greyed out.
4. Restart the game and check that the stash and roubles are unchanged.

## If something fails
Open an issue with the build errors, or `BepInEx/LogOutput.log` and the server log.

## Credits
These projects were used as references for how SPT mods work:
[HideoutInProgress](https://github.com/tyfon7/hip),
[HideoutAutoBuy](https://github.com/SUMU010/HideoutAutoBuy),
[SkinService](https://github.com/Avehulian/SkinService),
[MoreCheckmarks](https://github.com/TommySoucy/MoreCheckmarks),
[UltimateFlea](https://github.com/SVAR316/UltimateFlea),
[QuickSell 5.0 port](https://github.com/Crystalpiny/QuickSell-SPT-5.0BE).

## License
MIT, see [LICENSE](LICENSE).
