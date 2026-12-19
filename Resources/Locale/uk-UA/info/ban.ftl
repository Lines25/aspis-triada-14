# ban
cmd-ban-desc = Банить когось
cmd-ban-help = Використання: ban <ім'я або ID користувача> <причина> [тривалість у хвилинах; пропустіть або вкажіть 0 для безстрокового бану]
cmd-ban-player = Не вдалося знайти гравця з таким ім'ям.
cmd-ban-invalid-minutes = {$minutes} — неприпустима кількість хвилин!
cmd-ban-invalid-severity = {$severity} — неприпустимий рівень тяжкості!
cmd-ban-invalid-arguments = Неприпустима кількість аргументів
cmd-ban-hint = <ім'я/ID користувача>
cmd-ban-hint-reason = <причина>
cmd-ban-hint-duration = [тривалість]
cmd-ban-hint-severity = [тяжкість]

cmd-ban-hint-duration-1 = Назавжди
cmd-ban-hint-duration-2 = 1 день
cmd-ban-hint-duration-3 = 3 дні
cmd-ban-hint-duration-4 = 1 тиждень
cmd-ban-hint-duration-5 = 2 тижні
cmd-ban-hint-duration-6 = 1 місяць

# ban panel
cmd-banpanel-desc = Відкриває панель банів
cmd-banpanel-help = Використання: banpanel [ім'я або guid користувача]
cmd-banpanel-server = Цю команду не можна використовувати з консолі сервера
cmd-banpanel-player-err = Вказаного гравця не знайдено

# listbans
cmd-banlist-desc = Показує активні бани користувача.
cmd-banlist-help = Використання: banlist <ім'я або ID користувача>
cmd-banlist-empty = Активних банів для {$user} не знайдено
cmd-banlistF-hint = <ім'я/ID користувача>

cmd-ban_exemption_update-desc = Встановлює гравцеві виключення для певного типу бану.
cmd-ban_exemption_update-help = Використання: ban_exemption_update <player> <flag> [<flag> [...]]
    Вкажіть кілька прапорців, щоб надати гравцеві кілька виключень із банів.
    Щоб прибрати всі виключення, запустіть цю команду з єдиним прапорцем "None".

cmd-ban_exemption_update-nargs = Очікується принаймні 2 аргументи
cmd-ban_exemption_update-locate = Не вдалося знайти гравця '{$player}'.
cmd-ban_exemption_update-invalid-flag = Неприпустимий прапорець '{$flag}'.
cmd-ban_exemption_update-success = Оновлено прапорці виключення з банів для '{$player}' ({$uid}).
cmd-ban_exemption_update-arg-player = <player>
cmd-ban_exemption_update-arg-flag = <flag>

cmd-ban_exemption_get-desc = Показує виключення з банів для певного гравця.
cmd-ban_exemption_get-help = Використання: ban_exemption_get <player>

cmd-ban_exemption_get-nargs = Очікується рівно 1 аргумент
cmd-ban_exemption_get-none = Користувач не має виключень із банів.
cmd-ban_exemption_get-show = Користувач має виключення для таких прапорців бану: {$flags}.
cmd-ban_exemption_get-arg-player = <player>

# Ban panel
ban-panel-title = Панель банів
ban-panel-player = Гравець
ban-panel-ip = IP
ban-panel-hwid = HWID
ban-panel-reason = Причина
ban-panel-last-conn = Використати IP та HWID з останнього підключення?
ban-panel-submit = Забанити
ban-panel-confirm = Ви впевнені?
ban-panel-tabs-basic = Основна інформація
ban-panel-tabs-reason = Причина
ban-panel-tabs-players = Список гравців
ban-panel-tabs-role = Інформація про бан ролі
ban-panel-no-data = Потрібно вказати користувача, IP або HWID для бану
ban-panel-invalid-ip = Не вдалося розібрати IP-адресу. Спробуйте ще раз
ban-panel-select = Виберіть тип
ban-panel-server = Бан сервера
ban-panel-role = Бан ролі
ban-panel-minutes = Хвилини
ban-panel-hours = Години
ban-panel-days = Дні
ban-panel-weeks = Тижні
ban-panel-months = Місяці
ban-panel-years = Роки
ban-panel-permanent = Назавжди
ban-panel-ip-hwid-tooltip = Залиште поле порожнім і поставте галочку нижче, щоб використати дані останнього підключення
ban-panel-severity = Тяжкість:
ban-panel-erase = Стерти повідомлення чату та гравця з раунду

# Ban string
server-ban-string = {$admin} створив бан сервера тяжкості {$severity}, що спливає {$expires}, для [{$name}, {$ip}, {$hwid}], причина: {$reason}
server-ban-string-no-pii = {$admin} створив бан сервера тяжкості {$severity}, що спливає {$expires}, для {$name}, причина: {$reason}
server-ban-string-never = ніколи

# Kick on ban
ban-kick-reason = Вас забанено
