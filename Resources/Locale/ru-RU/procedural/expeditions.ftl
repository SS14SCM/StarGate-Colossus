salvage-expedition-structure-examine = Это необходимо [color=#B02E26]уничтожить[/color]
salvage-expedition-structure-remaining =
    Осталось разрушить { $count } { $count ->
        [one] цель.
        [few] цели.
       *[other] целей.
    }
salvage-expedition-megafauna-remaining = Осталось { $count } мегафауны.
salvage-expedition-type = Миссии
salvage-expedition-window-title = Планетарные экспедиции
scm-expedition-orbit = Орбитальный обзор
scm-expedition-schematic = Вращайте мышью • Метки условны
scm-expedition-overview = Все районы
scm-expedition-areas = Районы высадки
scm-expedition-site = Район { $id }
scm-expedition-select = Выберите район высадки
scm-expedition-normal = Обычные условия
scm-expedition-empty = Заданий пока нет
scm-expedition-depart = Принять задание и вылететь
salvage-expedition-window-difficulty = Сложность:
salvage-expedition-window-details = Подробности:
salvage-expedition-window-hostiles = Враги:
salvage-expedition-window-duration = Продолжительность:
salvage-expedition-window-biome = Биом:
salvage-expedition-window-rewards = Награды:
salvage-expedition-window-claimed = Принято
salvage-expedition-window-claim = Принять
salvage-expedition-window-modifiers = Модификаторы:
# Expedition descriptions
salvage-expedition-desc-mining = Собирайте ресурсы в этой зоне.
#  You will be taxed {$tax}% of the resources collected.
salvage-expedition-desc-structure =
    { $count ->
        [one] Уничтожьте { $count } { $structure } в этой зоне.
       *[other] Уничтожьте { $count } { $structure } в этой зоне.
    }
salvage-expedition-desc-elimination = Убейте большое и опасное существо в этой зоне.
salvage-expedition-type-Mining = Добыча
salvage-expedition-type-Destruction = Уничтожение
salvage-expedition-type-Elimination = Устранение
salvage-expedition-difficulty-Minimal = Минимальная
salvage-expedition-difficulty-Minor = Низкая
offering-window-claimed = Принято
offering-window-claim = Принять
salvage-expedition-window-next = Обновление списка
scm-expedition-recharging = Перезарядка БСС
# Expedition descriptions
salvage-expedition-difficulty-players = Рекомендовано утилизаторов:
#  С вас удержат налог в размере { $tax }% от добытых ресурсов.
salvage-expedition-difficulty-Moderate = Умеренная
salvage-expedition-difficulty-Hazardous = Высокая
salvage-expedition-difficulty-Extreme = Экстремальная
salvage-expedition-difficulty-ExtremePlus = Экстремальная+
ent-SCMSpaceCashExpeditionExtremePlus = кредиты (120 000)
    .desc = { ent-SpaceCashExpedition.desc }
# Runner
salvage-expedition-not-all-present = Не все утилизаторы вернулись на борт шаттла!
# Runner
salvage-expedition-announcement-countdown-minutes =
    До окончания экспедиции осталось { $duration } { $duration ->
        [one] минута
        [few] минуты
       *[other] минут
    }.
salvage-expedition-announcement-countdown-seconds =
    До окончания экспедиции осталось { $duration } { $duration ->
        [one] секунда
        [few] секунды
       *[other] секунд
    }.
salvage-expedition-reward-description = Награда за завершение миссии
salvage-expedition-announcement-dungeon = Подземелье расположено от вас на { $direction }.
salvage-expedition-completed = Экспедиция окончена.
salvage-light-mod-daylight = Дневной
salvage-light-mod-evening = Вечерний
salvage-light-mod-night = Ночной
salvage-temperature-mod-room-temperature = Стандартная температура
salvage-temperature-mod-hot = Жарко
salvage-temperature-mod-high-temperature = Высокая температура
salvage-temperature-mod-extreme-heat = Экстремально жарко
salvage-temperature-mod-cold = Холодно
salvage-temperature-mod-low-temperature = Низкая температура
salvage-temperature-mod-extreme-cold = Экстремально холодно
salvage-air-mod-no-atmosphere = Без атмосферы
salvage-air-mod-breathable-atmosphere = Пригодная для дыхания атмосфера
salvage-air-mod-dangerous-atmosphere = Опасная атмосфера
salvage-air-mod-toxic-atmosphere = Токсичная атмосфера
salvage-air-mod-volatile-atmosphere = Нестабильная атмосфера

# Биомы экспедиций
salvage-biome-mod-caves = Пещеры
salvage-biome-mod-grasslands = Луга
salvage-biome-mod-snow = Снежная тайга
salvage-biome-mod-lava = Вулкан
salvage-dungeon-mod-lava-brig = Лавовый бриг
salvage-dungeon-mod-snowy-labs = Снежные лаборатории
salvage-dungeon-mod-experiment = Эксперимент
salvage-dungeon-mod-haunted = Призрачный
salvage-dungeon-mod-mineshaft = Шахты

scm-rescue-title = Спасение экспедиций
scm-rescue-empty = Активных экспедиций нет
scm-rescue-unknown = Нет данных об экипаже
scm-rescue-summary = В сознании { $alive } из { $total }
scm-rescue-crew = В критическом состоянии { $critical } · Погибло { $dead } · Нет сигнала { $missing }
scm-rescue-time = До эвакуации { $time }
scm-rescue-return = Медицинский шаттл может вернуться в сектор отдельно с теми, кто на борту. Экспедиция продолжится. Если остаться, шаттл вернётся автоматически при завершении задания.
scm-rescue-evacuate = Вернуться в сектор
scm-rescue-evacuated = Эвакуировано { $count }
scm-rescue-leaving = Медицинский шаттл { $ship } готовится вернуться в сектор. Экспедиция продолжается.
scm-rescue-return-failed = Не удалось начать эвакуацию. Повторите попытку.
scm-rescue-assigned = Спасатели назначены
scm-rescue-late = Недостаточно времени
scm-rescue-launch = Вылететь на помощь
scm-rescue-incoming = К вам направляется медицинский корабль { $ship }.
scm-rescue-unavailable = Вылет недоступен. Проверьте статус экспедиции и наличие места для посадки.
scm-rescue-en-route = Дождитесь прибытия спасателей.
scm-rescue-all = Все планеты
scm-rescue-far = Вне зоны вылета
scm-rescue-approach = Для вылета подойдите к планете { $planet } на расстояние до 2 000 м.
scm-rescue-biocode = Биокод допускает на спасательный рейс только персонал медцентра и Колосса.
scm-rescue-passenger = Вылет отменён. Биокод не прошёл проверку у { $name }.
