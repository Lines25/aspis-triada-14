gas-deposit-drill-no-resources = Тут нічого видобувати!
gas-deposit-drill-system-examined = Екстрактор налаштовано на [color={$statusColor}]{PRESSURE($pressure)}[/color].
gas-deposit-drill-system-examined-amount = Екстрактор повідомляє, що залишилося {
    $value ->
        [0] [color={$statusColor}]майже нічого[/color].
        *[other] приблизно [color={$statusColor}]{GASQUANTITY($value)}[/color].
    }
gas-deposit-drill-system-examined-yield = Екстрактор повідомляє, що залишилося [color={$statusColor}]{NATURALFIXED($yield, 1)}%[/color]{
    $hitMinimum ->
        [false] ресурсу.
        *[other] ресурсу, і глибокі поклади досягнуто.
    }

gas-deposit-extraction-rate = швидкість видобутку
