health-scale-display =
    { $deltasign ->
        [-1] { $kind } пошкодження на [color=green]x{ $amount }[/color]
         [0] { $kind } пошкодження на x{ $amount }
         [1] { $kind } пошкодження на [color=red]x{ $amount }[/color]
        *[other] { $kind } пошкодження на x{ $amount }
    }

reagent-effect-guidebook-health-scale =
    { $chance ->
        [1] Множник до наявних { $changes }
       *[other] Має { $chance }% шанс помножити наявні { $changes }
    }

reagent-effect-guidebook-claws-growth =
    { $chance ->
        [1] Вирощує
        *[other] вирощувати
    } кігті зі швидкістю { $amount }x під час метаболізму

reagent-effect-guidebook-claws-growth-suppression =
    { $chance ->
        [1] Пригнічує
        *[other] пригнічувати
    } ріст кігтів.
