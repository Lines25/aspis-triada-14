### Examine

gas-turbine-examine-stator-null = Схоже, бракує статора.
gas-turbine-examine-stator = Є статор.

gas-turbine-examine-blade-null = Схоже, бракує лопатки турбіни.
gas-turbine-examine-blade = Є лопатка турбіни.

gas-turbine-spinning-0 = Лопатки не обертаються.
gas-turbine-spinning-1 = Лопатки повільно обертаються.
gas-turbine-spinning-2 = Лопатки обертаються.
gas-turbine-spinning-3 = Лопатки швидко обертаються.
gas-turbine-spinning-4 = [color=red]Лопатки обертаються неконтрольовано![/color]

gas-turbine-damaged-0 = Схоже, стан добрий.[/color]
gas-turbine-damaged-1 = Турбіна трохи подряпана.[/color]
gas-turbine-damaged-2 = [color=yellow]Турбіна сильно пошкоджена.[/color]
gas-turbine-damaged-3 = [color=orange]Вона критично пошкоджена![/color]

gas-turbine-ruined = [color=red]Вона повністю зламана![/color]

### Popups

# Shown when an event occurs
gas-turbine-overheat = {$owner} відкриває аварійний клапан скидання перегріву!
gas-turbine-explode = {CAPITALIZE(THE($owner))} розриває себе на шматки!

# Shown when damage occurs
gas-turbine-spark = {CAPITALIZE(THE($owner))} починає іскрити!
gas-turbine-spark-stop = {CAPITALIZE(THE($owner))} перестає іскрити.
gas-turbine-smoke = {CAPITALIZE(THE($owner))} починає диміти!
gas-turbine-smoke-stop = {CAPITALIZE(THE($owner))} перестає диміти.

# Shown during repairs
gas-turbine-repair-fail-blade = Спершу треба замінити лопатку турбіни, щоб це можна було відремонтувати.
gas-turbine-repair-fail-stator = Спершу треба замінити статор, щоб це можна було відремонтувати.
gas-turbine-repair-ruined = Ви ремонтуєте корпус {THE($target)} за допомогою {THE($tool)}.
gas-turbine-repair-partial = Ви ремонтуєте частину пошкоджень {THE($target)} за допомогою {THE($tool)}.
gas-turbine-repair-complete = Ви завершуєте ремонт {THE($target)} за допомогою {THE($tool)}.
gas-turbine-repair-no-damage = На {THE($target)} немає пошкоджень для ремонту за допомогою {THE($tool)}.

# Anchoring warnings
gas-turbine-unanchor-warning = Не можна відкріпити {THE($owner)}, поки турбіна обертається!
gas-turbine-anchor-warning = Недійсна позиція для кріплення.

gas-turbine-eject-fail-speed = Не можна вийняти частини турбіни, поки вона обертається!
gas-turbine-insert-fail-speed = Не можна вставити частини турбіни, поки вона обертається!

### UI

# Shown when using the UI
gas-turbine-ui-tab-main = Керування
gas-turbine-ui-tab-parts = Частини

gas-turbine-ui-rpm = об/хв

gas-turbine-ui-overspeed = ПЕРЕВИЩЕННЯ ШВИДКОСТІ
gas-turbine-ui-overtemp = ПЕРЕГРІВ
gas-turbine-ui-stalling = ЗУПИНКА
gas-turbine-ui-undertemp = НЕДОГРІВ

gas-turbine-ui-flow-rate = Швидкість потоку
gas-turbine-ui-stator-load = Навантаження статора

gas-turbine-ui-blade = Лопатка турбіни
gas-turbine-ui-blade-integrity = Цілісність
gas-turbine-ui-blade-stress = Напруження

gas-turbine-ui-stator = Статор турбіни
gas-turbine-ui-stator-potential = Потенціал
gas-turbine-ui-stator-supply = Подача

gas-turbine-ui-power = { POWERWATTS($power) }

gas-turbine-ui-locked-message = Керування заблоковано.
gas-turbine-ui-footer-left = Небезпека: швидкісні механізми.
gas-turbine-ui-footer-right = 2.1 REV 1
