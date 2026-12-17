armor-plate-break = Ваша {$plateName} розбилася!
armor-plate-examine-with-plate = Встановлено [color=yellow]{$plateName}[/color]. Міцність: [color={$durabilityColor}]{$percent}%[/color]
armor-plate-examine-with-plate-simple = Встановлено [color=yellow]{$plateName}[/color].
armor-plate-examine-no-plate = Бронеплиту не встановлено.
armor-plate-examine-no-storage = Немає відсіку для бронеплит.

armor-plate-examinable-verb-text = Властивості плити
armor-plate-examinable-verb-message = Оглянути характеристики захисту та міцності.

armor-plate-attributes-examine = Ця бронеплита:
armor-plate-initial-durability = Розрахована на [color=yellow]{ $durability }[/color] стандартних одиниць пошкоджень.

armor-plate-item-durability = Міцність: [color={$durabilityColor}]{$percent}%[/color]

armor-plate-gait-speed = швидкість
armor-plate-gait-walk = швидкість ходи
armor-plate-gait-sprint = швидкість бігу

armor-plate-speed-display =
    { $deltasign ->
        [-1] Збільшує вашу {$gait} на [color=yellow]{$speedPercent}%[/color].
         [0] Не впливає на вашу швидкість.
         [1] Зменшує вашу {$gait} на [color=yellow]{$speedPercent}%[/color].
        *[other] Не повинно мати такого значення швидкості!
    }

armor-plate-ratios-display =
    { $deltasign ->
        [-1] [color=cyan]Поглинає[/color] [color=yellow]{$ratioPercent}%[/color] [color=yellow]{$dmgType}[/color] і отримує це як [color=yellow]x{$multiplier}[/color] шкоди міцності.
         [0] Не зазнає впливу {$dmgType}
         [1] [color=fuchsia]Підсилює[/color] [color=yellow]{$dmgType}[/color] на [color=yellow]{$ratioPercent}%[/color] і отримує додану шкоду як [color=yellow]x{$multiplier}[/color] шкоди міцності.
        *[other] {$dmgType} не повинен мати такого значення поглинання!
    }
armor-plate-stamina-value = Завдає [color=yellow]{$multiplier}%[/color] поглинутої шкоди як шкоду витривалості.
