# Открытие нужной станции через API

`POST /api/station/open` принимает полный путь к существующему локальному `.rsstn`.
Он больше не требует `%LOCALAPPDATA%/RobotStudioApiCore/TestStations` и имени
`API_Core_Test_*`. Можно выбрать файл на другом локальном диске, с пробелами и
Unicode в имени. Сам API работает на `127.0.0.1:8766` с прежним токеном.

Изменение требует обновить add-in и безопасно перезапустить RobotStudio.
`GET /api/status.stationOpenPathScope` у новой версии равен `LocalAbsoluteRsstn`.
Замена только PowerShell-скриптов не обновляет уже загруженную DLL.

## Известное ограничение

На RobotStudio 26.3.11844.1 открытие после штатной инициализации принято, а холодный
`Station.LoadAsync` падает в `GeoPart.Facet`. В установленной версии сервис геометрии
регистрируется при инициализации Station subsystem, а плагин с `Dependencies=None`
может работать раньше. Замена зависимости на `Station` только откладывает запуск
API до загрузки подсистемы и сама по себе не даёт холодного открытия через API.

Для холодного открытия добавлен необязательный **`initializeHost:true`** (по умолчанию
false). До единственного вызова LoadAsync он выполняет уже используемую API команду
`FileNewStation`, ждёт готовности, сохраняет пустую служебную станцию в
`TestStations/<requestId>/API_Core_Test_<requestId>.rsstn` и закрывает только эту
чистую пустую станцию. Оба созданных файла — первоначальный файл хоста и API-копия —
остаются на диске; их пути возвращаются в `result.hostInitialization.creation`.
Затем повторно проверяются пустой host и SHA входа и загружается нужный файл.
Это явный обход инициализации, а не исправление внутреннего SDK. Живая приёмка
нового режима ещё не выполнена. Private API и повторов LoadAsync нет.

Если служебная станция изменилась, появились другие проекты или закрытие не
подтверждено, операция останавливается и входной файл не загружается. При отказе
позже служебный файл всё равно остаётся по пути с исходным requestId. Уже открытая
пользовательская станция блокирует операцию до создания служебной станции.

При отказе сохранить прежний ID, job/state и локальный stack trace. Не менять ID
ради повторного открытия после неопределённого результата.

## Подготовка

Нужны `projects=[]`, отсутствие active project, неактивный симулятор и time=0.
Текущие проекты API сам не закрывает и не сохраняет. Сначала проверяются документы,
несохранённая работа, контроллер и результаты симуляции. Если станция dirty после
диагностики, не сбрасывайте флаг и не закрывайте её с потерей состояния.

Выберите доверенный файл. Загрузка может запускать связанные виртуальные контроллеры
силами RobotStudio. `acknowledgeControllerStartup:true` обязателен даже при
`readOnly:true`; read-only не гарантирует отсутствия startup эффектов и не разрешает
RAPID/моторы/движение. Для нынешней приёмки нужны станции без контроллеров.
Защищённые ST_Palletizing_80* не открывать ради теста.

## Запрос и PowerShell 7

```json
{
  "requestId": "112233445566778899aabbccddeeff00",
  "stationFile": "D:\\Stations\\Моя станция.rsstn",
  "expectedSha256": "<64 hex SHA-256 выбранного файла>",
  "acknowledgeControllerStartup": true,
  "readOnly": true,
  "initializeHost": true
}
```

`readOnly` — необязательный boolean, по умолчанию false для совместимости.
`initializeHost` также строгий boolean; false или отсутствие сохраняет прямой путь
загрузки для уже инициализированного RobotStudio. True создаёт служебную станцию
даже на тёплом хосте, поэтому включайте его только при необходимости.
Путь абсолютный, до 1024 символов. UNC/сетевые пути, устройства, ADS-потоки,
относительные пути, links/junctions и неоднозначные Windows имена отклоняются.
Переменные окружения сервер не разворачивает. Поиск по одному имени по всему
компьютеру не выполняется. Copy/Save As пока создают новые файлы в API TestStations.

Создайте собственную новую директорию доказательств вне исходников один раз,
например `D:/tuke_work/RoboStud/test_core_api/open-my-station`. Затем:

```powershell
Import-Module ./scripts/RobotStudioApi.psm1 -Force
$file = 'D:\Stations\Моя станция.rsstn'
$id = [guid]::NewGuid().ToString('N')
$json = [ordered]@{
  requestId = $id
  stationFile = [IO.Path]::GetFullPath($file)
  expectedSha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
  acknowledgeControllerStartup = $true
  readOnly = $true
  initializeHost = $true
} | ConvertTo-Json -Compress

$intent = New-RsApiIntent -Directory 'D:/tuke_work/RoboStud/test_core_api/open-my-station' `
  -Route '/api/station/open' -Json $json
$receipt = Invoke-RsApiIntent -IntentPath $intent
$receipt.Job

# После потери ответа — только чтение прежнего ID:
$receipt = Receive-RsApiJob -IntentPath $intent
```

Токен считывается клиентом при запросе; при перенаправленном LOCALAPPDATA укажите
настоящий `-TokenPath`. Принятие — `202/jobId`, окончательный ответ внутри job.result.
Перед POST на диске уже должны быть точные JSON и UUID. Менять тело с прежним ID
нельзя; readOnly также входит в точный fingerprint операции.
initializeHost также входит в fingerprint: добавлять его в прежний failed/uncertain
intent нельзя. После неопределённого открытия не пытайтесь этим флагом восстановить
тот же процесс; сначала требуется ручная сверка и безопасный новый сеанс.

## Проверка и диагностика

Job done/false возвращает stationId, stationFile, фактический readOnly, sha256,
stationDirty, openedProjectIds, controllers и mappings. Сверьте ID И путь с
новыми GET status/projects/simulation/controllers и объекты по ID. Присутствие
правильного файла само по себе не означает успешного открытия. Хэш проверяется
до и после загрузки; это не блокировка сторонних изменений и не проверка всех
зависимостей. API не вызывает Save, команды запуска контроллера, RAPID, моторы,
синхронизацию или симуляцию.

При ошибке после SDK вызова может остаться загруженная станция/файловый handle;
outcomeUncertain требует фактической сверки. Дополнительный локальный файл
`%LOCALAPPDATA%/RobotStudioApiCore/Diagnostics/StationOpen/<jobId>.failure.json`
содержит ограниченные exception type/HResult/stack, без сообщений исключений,
заголовков и токена. Он не передаётся по HTTP и не заменяет job/state.

GET jobs/id/state для open может читать хэш ровно того входного `.rsstn`, который
сохранён в запросе, даже вне TestStations. Файл не открывается в SDK, результат
задания не исправляется и новый POST не создаётся.
