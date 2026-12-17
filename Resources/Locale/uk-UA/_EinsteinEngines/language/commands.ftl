command-list-langs-desc = Показати мови, якими ваша поточна сутність може говорити зараз.
command-list-langs-help = Використання: {$command}

command-saylang-desc = Надіслати повідомлення певною мовою. Щоб вибрати мову, вкажіть її назву або позицію в списку мов.
command-saylang-help = Використання: {$command} <id мови> <повідомлення>. Приклад: {$command} TauCetiBasic "Привіт світ!". Приклад: {$command} 1 "Привіт світ!"

command-language-select-desc = Вибрати поточну розмовну мову вашої сутності. Можна вказати назву мови або її позицію в списку мов.
command-language-select-help = Використання: {$command} <id мови>. Приклад: {$command} 1. Приклад: {$command} TauCetiBasic

command-language-spoken = Розмовна:
command-language-understood = Зрозуміла:
command-language-current-entry = {$id}. {$language} - {$name} (поточна)
command-language-entry = {$id}. {$language} - {$name}

command-language-invalid-number = Номер мови має бути від 0 до {$total}. Або вкажіть назву мови.
command-language-invalid-language = Мови {$id} не існує, або ви не можете нею говорити.

# Toolshed

command-description-language-add = Додає нову мову до вказаної сутності. Два останні аргументи вказують, чи має вона бути розмовною/зрозумілою. Приклад: 'self language:add "Canilunzt" true true'
command-description-language-rm = Видаляє мову з указаної сутності. Працює так само, як language:add. Приклад: 'self language:rm "TauCetiBasic" true true'.
command-description-language-lsspoken = Показує всі мови, якими сутність може говорити. Приклад: 'self language:lsspoken'
command-description-language-lsunderstood = Показує всі мови, які сутність розуміє. Приклад: 'self language:lssunderstood'

command-description-translator-addlang = Додає нову цільову мову до вказаного перекладача. Деталі див. у language:add.
command-description-translator-rmlang = Видаляє цільову мову з указаного перекладача. Деталі див. у language:rm.
command-description-translator-addrequired = Додає нову обов'язкову мову до вказаного перекладача. Приклад: 'ent 1234 translator:addrequired "TauCetiBasic"'
command-description-translator-rmrequired = Видаляє обов'язкову мову з указаного перекладача. Приклад: 'ent 1234 translator:rmrequired "TauCetiBasic"'
command-description-translator-lsspoken = Показує всі розмовні мови вказаного перекладача. Приклад: 'ent 1234 translator:lsspoken'
command-description-translator-lsunderstood = Показує всі зрозумілі мови вказаного перекладача. Приклад: 'ent 1234 translator:lsunderstood'
command-description-translator-lsrequired = Показує всі обов'язкові мови вказаного перекладача. Приклад: 'ent 1234 translator:lsrequired'

command-language-error-this-will-not-work = Це не спрацює.
command-language-error-not-a-translator = Сутність {$entity} не є перекладачем.
