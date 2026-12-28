# Hideout Flea Buyer 1.1.0 (SPT 5.0.1)

Adds a **BUY FROM FLEA** button to the hideout upgrade menu. It buys the items you still need at the lowest
flea market prices. Items that must be found in raid are never bought and items that are locked on flea are counted as unavailable. This has been tested in-game and appears to have no issues.

## Build From Source
1. Needs the .NET 10 SDK. Double-click `build.bat`. It creates `HideoutFleaBuyer-1.1.0_SPT5.zip`.
2. Close the game and server, then extract that zip into your SPT folder. Both DLLs are needed.

## Installing
1. Extract `HideoutFleaBuyer-1.1.0_SPT5.zip`
2. Drag folder contents into your SPT directory.
3. Done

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

## Disclaimer
THIS IS A MOD FOR SPT AND HAS ZERO CONNECTION TO THE EFT LIVE BUILD OR BSG THEMSELVES. DO NOT TRY AND USE THIS ON LIVE BUILDS IT WILL NOT WORK.

## License
MIT, see [LICENSE](LICENSE).
