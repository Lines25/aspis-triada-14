## UI
shipyard-console-preview = Preview
shipyard-console-header-saved-ships = Transfer ownership of saved ships to your other characters or delete them here
shipyard-console-saved = {$owner} shuttle {$vessel} stored to drydock berth #{$berth} by {$player}.
shipyard-console-save-appraisal-label = Estimated deployment fee after tax:{" "}
shipyard-console-save-appraisal-no-ship-selected-text = Select ship
shipyard-console-tax-rate-label = Deployment tax rate:{" "}
shipyard-console-tax-rate-price-label = { TOSTRING($tax, "P0") }

## Drydock
shipyard-console-tab-purchase = Purchase
shipyard-console-tab-drydock = Drydock
shipyard-console-tab-carrier = Carrier
shipyard-console-retrieve-button = Retrieve
shipyard-console-retrieve-cooldown-button = Retrieve ({$time})
shipyard-console-retrieve-cooldown-tooltip = Your account retrieved a ship recently and must wait before retrieving another.

shipyard-console-store-button = Store
shipyard-console-clean-button = Clean & store

shipyard-console-store-reclaim-button = Store reclaim
shipyard-console-store-no-fit-button = No berth fits

shipyard-console-store-item = #{$berth} {$class}
shipyard-console-store-too-small = Too small
shipyard-console-store-too-large = Too large
shipyard-console-store-too-large-note = Too large to store: {$tiles} tiles, the limit is {$max}.
shipyard-console-store-takes-landing = Accept the transfer offer into this slot.
shipyard-console-store-clean-tooltip = Store this ship and have it cleaned of loose items at the drydock.

shipyard-console-lockout-title = ACCESS DENIED
shipyard-console-lockout-subtitle = BIOMETRIC MISMATCH
shipyard-console-lockout-body = This card is registered to another operator.

shipyard-console-no-id-title = NO ID CARD IN SLOT
shipyard-console-no-id-body = Please insert ID card into bottom slot.

shipyard-console-denied-subtitle = Provisioned equipment cannot be stored.
shipyard-console-purchase-ship-out = You already have a ship underway, or you have more than two ships out.

shipyard-console-reissue-ship = · {$class} · in space
shipyard-console-reissue-button = Transfer deed
shipyard-console-reissue-tooltip = Moves this ship's deed to the inserted card and removes it from every other card.

shipyard-console-store-not-docked = Ship must be docked to this station first before storing.
shipyard-console-store-not-docked-note = Not docked at this station.
shipyard-console-store-not-docked-ship-note = Not docked to this carrier ship.
shipyard-console-carrier-banner = Carrier ship - This can store and retrieve {$max}-class hulls only.
shipyard-console-carrier-host-note = This ship is too small to act as a carrier: it needs to be a {$min}-class hull or larger.
shipyard-console-carrier-too-large-note = A carrier ship can only take {$max}-class hulls.

shipyard-console-deed-ship = · {$class}
shipyard-console-deed-ship-new = · {$class} · never stored
shipyard-console-berths-free = {$free} of {$total} berths free
shipyard-console-berths-limit = {" "}· {$owned}/{$limit} owned by this bank account
shipyard-console-berth-limit = This character already owns {$limit} berths.
shipyard-console-berth-max = You have reached max amount of berths! ({$owned}/{$limit})
shipyard-console-berth-class-limit = This character already owns the maximum {$class} berths allowed.

shipyard-console-storing-button = Storing
shipyard-console-retrieving-button = Retrieving
shipyard-console-storing-percent-button = Storing {$percent}%
shipyard-console-retrieving-percent-button = Retrieving {$percent}%
shipyard-console-berth-row = #{$berth}
shipyard-console-berth-row-class = {$class}
shipyard-console-berth-occupant = | {$ship}
shipyard-console-berth-occupant-class = | {$class}
shipyard-console-berth-empty = empty
shipyard-console-berth-row-empty = | Empty
shipyard-console-berth-row-incoming = | {$ship}, if accepted

shipyard-console-berth-incoming = {$ship}, if accepted
shipyard-console-berth-buy-button = Buy berth

shipyard-console-detail-select = Select a berth
shipyard-console-detail-select-ship = Select a ship
shipyard-console-detail-empty-title = Berth #{$berth}
shipyard-console-detail-stored = Stored
shipyard-console-detail-owned-character = [color=#999999]Owned character:[/color] [color=yellow]{$character}[/color]
shipyard-console-detail-berth-class = Berth class:
shipyard-console-detail-ship-class = Hull class:
shipyard-console-detail-appraisal = Appraisal:
shipyard-console-detail-upgrade-to = Upgrade to: {$class}
shipyard-console-detail-transfer-owner = Transfer this ship to one of your own characters.
shipyard-console-detail-delete-ship = Delete this ship without selling it. The berth itself is not sold, however.
shipyard-console-menu-rename = Rename…
shipyard-console-menu-move = Move…
shipyard-console-menu-transfer = Transfer…
shipyard-console-menu-sell = Sell…
shipyard-console-menu-no-appraisal = No appraisal
shipyard-console-menu-nowhere = Nowhere to go
shipyard-console-menu-sell-berth = Sell
shipyard-console-menu-delete-ship = Delete ship
shipyard-console-menu-transfer-owner = Transfer owner
shipyard-console-transfer-accept-button = Accept
shipyard-console-transfer-decline-button = Decline
shipyard-console-transfer-cancel-button = Cancel

shipyard-console-transfer-offers = offers
shipyard-console-transfer-into = · {$class} · into #{$berth}
shipyard-console-transfer-no-room = · {$class} · no free berth fits
shipyard-console-transfer-minutes-left = {$minutes} m left
shipyard-console-transfer-seconds-left = {$seconds} s left
shipyard-console-transfer-escrow = offered to {$name}
shipyard-console-transfer-escrow-short = offering
shipyard-console-transfer-someone = another captain
shipyard-console-transfer-picker-title = Transfer {$ship}
shipyard-console-transfer-picker-placeholder = Captain's name
shipyard-console-transfer-picker-body = {$ship} cannot be retrieved from berth #{$berth} while the offer stands. The offer will expire {$minutes} minutes.
shipyard-console-transfer-picker-button = Offer
shipyard-console-transfer-picker-empty = No other captains online.
shipyard-console-transfer-picker-berths = {$count ->
    [one] 1 berth free
   *[other] {$count} berths free
}
shipyard-console-transfer-picker-no-berth = No berth fits
shipyard-console-transfer-warning = Last free berth. {$ship} would have nowhere to dock.
shipyard-console-transfer-your-ship = Your ship
shipyard-console-sell-title = Sell {$ship}
shipyard-console-sell-body = {$ship} sells for [bold]{$price}[/bold], {$percent}% of its {$appraisal} appraisal. Berth #{$berth} is freed.
shipyard-console-sell-warning = Cannot be undone.
shipyard-console-sell-button = Sell
shipyard-console-delete-title = Delete {$ship}
shipyard-console-delete-body = Are you sure? This [color=red]PERMANENTLY[/color] deletes your ship {$ship}. Berth #{$berth} is [color=yellow]NOT[/color] deleted.
shipyard-console-delete-button = Delete
shipyard-console-export-button = Export ship
shipyard-console-export-detail = Export this ship as a YML file
shipyard-console-rename-title = Rename {$ship}
shipyard-console-rename-body = Applied to ship on the next retrieve.
shipyard-console-rename-placeholder = Letters, digits, spaces, dashes
shipyard-console-rename-counter = {$count} / {$max}
shipyard-console-rename-button = Rename
shipyard-console-move-title = Move {$ship}
shipyard-console-move-button = Move
shipyard-console-move-item = Berth {$berth}
shipyard-console-prompt-cancel = Cancel

shipyard-console-clean-confirm-title = Cleaning confirmation for {$ship}
shipyard-console-clean-confirm-body = Are you sure you want to clean {$ship}? Your ship will be cleared of any loose items or hazards when it arrives at the drydock. [color=red]All loose items are sold, with you receiving 75 percent of the sell value. This request cannot be undone when it is made.[/color] [bold]There are no extra fees to cleaning a ship[/bold].
shipyard-console-clean-confirm-button = Clean {$ship}
shipyard-console-clean-sale-payment = You have been paid ${$amount} (after { TOSTRING($tax, "P0") } tax) for the {$count} item(s) sold during cleaning.
shipyard-console-store-preserved-moved = {$count} item(s) that cannot be stored with the ship were moved to the shipyard console.

shipyard-console-tax-confirm-title = Tax for {$ship}
shipyard-console-tax-confirm-body = {$ship} has been taxed for [bold]{$fee}[/bold]. In order to retrieve this ship, you must pay the tax fee. [color=yellow]Reminder: Future retrieves [bold]during this cycle[/bold] are not taxed.[/color]
shipyard-console-tax-confirm-button = Pay fee ({$fee})

shipyard-console-impound-tag = impounded
shipyard-console-impound-reason = [bold]Reason[/bold]: {$reason}
shipyard-console-impound-fee = [bold]Reclamation fee[/bold]: [bold]{$fee}[/bold]
shipyard-console-impound-fee-free = [bold]Reclamation fee[/bold]: none
shipyard-console-impound-unaffordable-note = Not enough credits: reclaiming it costs {$fee}.
shipyard-console-impound-locked-note = Cannot reclaim until an admin unlocks it. Ahelp to ask about it.
shipyard-console-impound-locked-pill = LOCKED
shipyard-console-impound-no-fit-button = No berth fits
shipyard-console-impound-reclaim-button = Reclaim
shipyard-console-impound-abandon-button = Abandon…
shipyard-console-impound-locked = An admin is holding that ship. Ahelp to ask about it.
shipyard-console-impound-unaffordable = Not enough funds: reclaiming it costs {$fee}.
shipyard-console-abandon-title = Abandon {$ship}
shipyard-console-abandon-body = The ship {$ship} will relinquished to the authorities instead of paying the release fee. You are not compensated for this action.
shipyard-console-abandon-warning = Cannot be undone.
shipyard-console-abandon-button = Abandon

shipyard-console-import-button = Import
shipyard-console-importing-button = Importing
shipyard-console-import-row-marker = new
shipyard-console-import-row-note = · old save
shipyard-console-view-berth = Berth
shipyard-console-view-import = Import ({ $count })
shipyard-console-import-none = Nothing to import
shipyard-console-import-prompt-title = Import { $ship }
shipyard-console-import-prompt-body = [color=#e0e0e0]{ $ship }[/color] slots into a [bold]new berth[/bold], sized to its hull and granted with the import.

shipyard-console-error-vessel-unavailable = Purchase failed: that vessel is not available to you.
shipyard-console-error-vessel-load-failed = Purchase failed: the vessel's ship file could not be loaded.
shipyard-console-error-sale-loaded-from-save = Sale failed: this vessel was loaded from a saved manifest and cannot be sold.
shipyard-console-error-no-berths = You do not own any berths!
shipyard-console-error-no-ships = You do not have any saved ships!

shipyard-console-import-error-in-progress = Import failed: Another import is already running.
shipyard-console-import-error-disabled = Import failed: Legacy ship imports are disabled on this server.
shipyard-console-import-error-no-account = Import failed: No player account found for this character.
shipyard-console-import-error-barred = Import failed: This role cannot import ships.
shipyard-console-import-error-carrier = Import failed: Imports are done at a station, not a carrier.
shipyard-console-import-error-stale-offer = Import failed: That file is not on the current import list.
shipyard-console-import-error-no-character = Import failed: No character found for this session.
shipyard-console-import-error-no-session = Import failed: No active connection found for this character.
shipyard-console-import-error-empty-file = Import failed: The selected file is empty.
shipyard-console-import-error-already-imported = Import failed: This file has already been imported.
shipyard-console-import-error-budget = Import failed: You have reached the import limit for this account.
shipyard-console-import-error-load-failed = Import failed: The ship file could not be loaded. It may be corrupted.
shipyard-console-import-error-invalid-grid = Import failed: The loaded file did not produce a valid ship.
shipyard-console-import-error-already-filed = Import failed: This ship is already filed.
shipyard-console-import-error-too-large = Import failed: The hull has {$tiles} tiles, over the drydock limit of {$max}.
shipyard-console-import-error-too-large-warning = Import warning: This hull has {$tiles} tiles, over the drydock limit of {$max}. The max size limit has been temporarily removed in order to acommodate for imports. Please make sure your ship is below the tile limit as soon as possible, otherwise you may not be able to load it when the limit is re-enabled. You can use the shuttle stats PDA cartridge available in loadouts in order to assist you with ship sizing. Your import is still loading, it has NOT failed.
shipyard-console-import-error-store-failed = Import failed: Could not file the ship ({$reason}).

shipyard-console-saved-ships-title = Saved Ships

shipyard-console-saved-ships-characters-header = Available characters for transfer
shipyard-console-saved-ships-transfer-select-ship = Select a ship first.
shipyard-console-saved-ships-transfer-hint = Press Transfer owner to pick a character.
shipyard-console-saved-ships-transfer-pick = Pick the character to receive { $ship }.
shipyard-console-saved-ships-transfer-only-one = You need another character to transfer this ship.
shipyard-console-saved-ships-transfer-berth-limit = This character has no room for another berth of this class.
shipyard-console-saved-ships-transfer-cancel = Cancel transfer
shipyard-console-saved-ships-transfer-confirm-title = Transfer { $ship }
shipyard-console-saved-ships-transfer-confirm-body = Give { $ship } to [bold]{ $character }[/bold]?
shipyard-console-saved-ships-transfer-confirm-button = Transfer
shipyard-console-saved-ships-unknown-character = Unknown character
shipyard-console-exporting = Exporting...
shipyard-console-export-done = Ship exported.
shipyard-console-export-failed = Export failed.

drydock-lobby-transfer-berth-limit = That character reaches the maximum berth limit of {$limit}!
drydock-lobby-transfer-berth-class-limit = That character already owns the maximum berths of that size class.
