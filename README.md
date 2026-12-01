# Skadi Teacher

Учительский клиент Skadi: WPF-дашборд + встроенный Kestrel (Minimal API) + SQLite.
См. спецификацию `docs/02-teacher-client.md` в основном репозитории.

## Запуск

```
dotnet run --project src/SkadiAdminTeacher
```

Данные — в `%ProgramData%\SkadiServer\skadi.db`. Сервер слушает порт **5123** (HTTP).

- Агентские эндпоинты (`/api/agents/*`) — Bearer-токен машины, регистрация через `POST /api/agents/register`.
- Админские эндпоинты (`/api/machines`, `/api/profiles`, `/api/override`, `/api/events`) — только с localhost.

## TODO (по спецификации)

- HTTPS с самоподписанным сертификатом, пиннинг отпечатка на агентах.
- Подтверждение регистрации машин в UI (сейчас — автоматически).
- Токен учителя для админских эндпоинтов (сейчас — ограничение по localhost).
- Правило брандмауэра: входящие на 5123 только из подсети кабинета.
- Резервное копирование SQLite по расписанию.
