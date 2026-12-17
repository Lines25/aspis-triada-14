### Popups
reactor-smoke-start = {CAPITALIZE(THE($owner))} починає диміти!
reactor-smoke-stop = {CAPITALIZE(THE($owner))} перестає диміти.
reactor-fire-start = {CAPITALIZE(THE($owner))} починає горіти!
reactor-fire-stop = {CAPITALIZE(THE($owner))} перестає горіти.

reactor-unanchor-melted = Не можна відкріпити {THE($owner)}, він вплавився в корпус!
reactor-unanchor-warning = Не можна відкріпити {THE($owner)}, поки він не порожній або гарячіший за 80C!
reactor-anchor-warning = Недійсна позиція для кріплення.

### Messages
reactor-smoke-start-message = ТРИВОГА: {CAPITALIZE(THE($owner))} досяг небезпечної температури: {$temperature}K. Втрутьтеся негайно, щоб запобігти розплавленню.
reactor-smoke-stop-message = {CAPITALIZE(THE($owner))} охолонув нижче небезпечної температури. Гарного дня.
reactor-fire-start-message = ТРИВОГА: {CAPITALIZE(THE($owner))} досяг КРИТИЧНОЇ температури: {$temperature}K. РОЗПЛАВЛЕННЯ НЕМИНУЧЕ.
reactor-fire-stop-message = {CAPITALIZE(THE($owner))} охолонув нижче критичної температури. Розплавлення відвернено.

reactor-temperature-dangerous-message = {CAPITALIZE(THE($owner))} має небезпечну температуру: {$temperature}K.
reactor-temperature-critical-message = {CAPITALIZE(THE($owner))} має критичну температуру: {$temperature}K.
reactor-temperature-cooling-message = {CAPITALIZE(THE($owner))} охолоджується: {$temperature}K.
# Triad
reactor-melting-message = НАДЗВИЧАЙНА СИТУАЦІЯ: {CAPITALIZE(THE($owner))} має {$temperature}K і починає плавитися. Евакуюйте реакторний відсік і корпус навколо нього.
reactor-meltdown-message = {CAPITALIZE(THE($owner))} катастрофічно перевантажився. Ймовірні радіоактивні уламки, випадання та пожежі охолоджувача. Очистіть довколишню територію.

reactor-melting-announcement = Ядерний реактор на станції починає плавитися. Рекомендовано евакуацію навколишньої території.
reactor-melting-announcement-sender = Ядерна надзвичайна ситуація

reactor-meltdown-announcement = Ядерний реактор на станції катастрофічно перевантажився. Ймовірні радіоактивні уламки, ядерне випадання та пожежі охолоджувача. Наполегливо рекомендується негайна евакуація навколишньої території.
reactor-meltdown-announcement-sender = Ядерне розплавлення

### UI
comp-nuclear-reactor-ui-locked = Заблоковано
comp-nuclear-reactor-ui-insert-button = Вставити
comp-nuclear-reactor-ui-remove-button = Дістати
comp-nuclear-reactor-ui-eject-button = Викинути

comp-nuclear-reactor-ui-view-change = Змінити вигляд
comp-nuclear-reactor-ui-view-temp = Вигляд температури
comp-nuclear-reactor-ui-view-neutron = Вигляд нейтронів
comp-nuclear-reactor-ui-view-fuel = Вигляд палива

comp-nuclear-reactor-ui-status-panel = Стан реактора
comp-nuclear-reactor-ui-reactor-temp = Температура
comp-nuclear-reactor-ui-reactor-rads = Радіація
comp-nuclear-reactor-ui-reactor-therm = Теплова потужність
comp-nuclear-reactor-ui-reactor-control = Керувальні стрижні
comp-nuclear-reactor-ui-therm-format = { POWERWATTS($power) }т

comp-nuclear-reactor-ui-footer-left = Небезпека: висока радіація.
comp-nuclear-reactor-ui-footer-right = 1.0 REV 1
