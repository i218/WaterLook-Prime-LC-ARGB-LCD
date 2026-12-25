# HTTP API

## Включение

В окне: **Локальный API: http://127.0.0.1:** — галочка и порт (по умолчанию 47371). Кнопка **Ключи…** создаёт и удаляет ключи. Пока нет ни одного ключа, на все запросы, кроме `/api/health`, приходит 401.

## Доступ и безопасность

- Сервер слушает только `127.0.0.1`: с других компьютеров он недоступен.
- Каждый запрос, кроме `GET /api/health`, требует ключ: `Authorization: Bearer <ключ>` или `X-Api-Key: <ключ>`.
- Ключ показывается один раз при создании. В `settings.json` хранится только его SHA-256.
- Заголовок `Host` должен быть локальным (`127.0.0.1` или `localhost`): так сайт в браузере не достучится до API через подмену DNS. Иначе — 403.
- Команды экрана и темы — не больше 5 за 2 секунды, иначе 429: через API нельзя устроить мигание экрана.
- Порт один на всех пользователей Windows: его слушает только копия пользователя, который сейчас за компьютером.

## Формат

- Тело запроса — JSON-объект в UTF-8. Ответ — всегда JSON.
- Числа можно передавать числом или строкой (`30` или `"30"`).
- Команды, которые меняют состояние, при успехе возвращают тот же объект, что `GET /api/status`.

## Команды

| Метод | Путь | Тело | Что делает |
|---|---|---|---|
| GET | `/api/health` | — | Без ключа: `{"ok": true}` |
| GET | `/api` | — | Список команд |
| GET | `/api/status` | — | Подключение, экран, тема, источник, последние показания процессора и видеокарты |
| POST | `/api/screen` | `{"on": true}` | Включить или погасить экран |
| POST | `/api/theme` | `{"theme": 0..2}` или `{"step": "next"\|"prev"}` или `{"sync": 0..2}` | Выбрать тему, шагнуть, поправить счёт без команды экрану |
| POST | `/api/source` | `{"source": "cpu"\|"gpu"\|"alternate"\|"manual", "alternateSeconds": 1..600}` | Что показывать |
| POST | `/api/manual` | `{"temp": "45.128", "load": 0..100, "mhz": 0..65535, "label": "cpu"\|"gpu"}` | Свои числа; любое поле можно не указывать; включает режим `manual` |
| POST | `/api/sending` | `{"enabled": false}` | Остановить или возобновить отправку данных |

Ограничения ручных чисел — как в окне, см. [руководство](user-guide.md#ручные-числа).

### GET /api/status

```json
{
  "connected": true,
  "status": "…",
  "screenOn": true,
  "autoOff": false,
  "theme": 0,
  "themeName": "Тема 0: чёрный фон, синие цифры",
  "sending": true,
  "source": "cpu",
  "alternateSeconds": 5,
  "shown": "cpu",
  "manual": { "label": "cpu", "temp": "40.0", "load": 0, "mhz": 0 },
  "cpu": { "temp": 44.0, "load": 3.1, "mhz": 4950 },
  "gpu": { "temp": 38.0, "load": 0.0, "mhz": 210 },
  "primeLcRunning": false
}
```

| Поле | Значение |
|---|---|
| `connected`, `status` | Найден ли экран; текст состояния из окна. |
| `screenOn` | Экран горит: включён и не погашен автоматикой. |
| `autoOff` | Экран погашен автоматикой (блокировка или сон). |
| `theme`, `themeName` | Тема по счёту программы. |
| `sending` | Идёт ли отправка данных раз в секунду. |
| `source`, `alternateSeconds` | Режим: `cpu`, `gpu`, `alternate`, `manual`. |
| `shown` | Что сейчас на экране: `cpu` или `gpu`. |
| `manual` | Ручные числа. |
| `cpu`, `gpu` | Последние показания; `null` там, где значение не читается. |
| `primeLcRunning` | Запущена ли программа ASUS (она мешает). |

## Ошибки

Тело ошибки: `{ "error": "<текст>" }`.

| Код | Когда |
|---|---|
| 400 | Неверный JSON, значение вне диапазона, нет обязательного поля. |
| 401 | Нет ключа, неверный ключ или ни одного ключа не создано. |
| 403 | Чужой заголовок `Host`. |
| 404 | Неизвестный путь. |
| 405 | Не тот метод. |
| 413 | Тело больше 64 КБ. |
| 429 | Больше 5 команд экрана и темы за 2 секунды. |
| 431 | Заголовки больше 16 КБ. |
| 503 | Экран недоступен (не найден, компьютером пользуется другой пользователь Windows). |

## Примеры

### PowerShell

```powershell
$base = 'http://127.0.0.1:47371'
$h = @{ Authorization = 'Bearer wl_…' }
Invoke-RestMethod "$base/api/status" -Headers $h
Invoke-RestMethod "$base/api/theme" -Method Post -Headers $h -ContentType application/json -Body '{"step":"next"}'
Invoke-RestMethod "$base/api/manual" -Method Post -Headers $h -ContentType application/json -Body '{"temp":"45.128","load":30,"mhz":4800,"label":"cpu"}'
Invoke-RestMethod "$base/api/source" -Method Post -Headers $h -ContentType application/json -Body '{"source":"cpu"}'
```

### curl

```sh
curl -H "Authorization: Bearer wl_…" http://127.0.0.1:47371/api/status
curl -X POST -H "Authorization: Bearer wl_…" -d '{"on":false}' http://127.0.0.1:47371/api/screen
```

<!-- nav -->
---

← [Руководство пользователя](user-guide.md) · [Оглавление](README.md) · [Экран и протокол](protocol.md) →
<!-- /nav -->
