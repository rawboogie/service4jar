# Пример настройки раннера для Gitflic

Регистрируем раннер в соответствии с инструкцией https://docs.gitflic.ru/latest/setup/runner/installpowershell

Основное
```
# регистрация
java -jar runner.jar register --url <url> --registration-token <token> --name <name> --tags "<tag1>, <name2>"
# старт зарегистрированного в терминале
java -jar runner.jar start --config=config/application.properties
```

Для регистрации двух и более раннеров на одном сервере делаем копию папки старого раннера.

Обновляем пути в конфигах, удаляем папку config, запускаем регистрацию в gitflic и установку сервиса.

В папку с раннером копируем файлы по основной инструкции [README.md](README.md)

## Пример ServiceName.conf для раннера

Переименовываем ServiceName.conf в gitflic-runner.conf
```
java=C:\Program Files\Java\jre\bin\java.exe
jar=C:\gitflic-runner\runner.jar
workdir=C:\gitflic-runner
appArgs=start --config=config/application.properties
log=C:\gitflic-runner\data\log\win-service-log.log
log.maxBytes=10485760
log.keep=5
stop.timeoutSec=30
restart.delaySec=5
restart.maxInWindow=5
restart.windowMin=10
```

Далее по основной инструкции [README.md](README.md)

## 2. Регистрации службы
Описание параметров находится в шаблоне конфига `
`
```
.\Manage-JarService.ps1 install -ServiceName gitflic-runner `
    -Java 'C:\Program Files\Java\jdk-27.0.1.1\bin\java.exe' `
    -Jar  'C:\source\gitflic-runner\runner.jar' `
    -AppArgs 'start --config=config/application.properties' `
    -LogFile 'C:\source\gitflic-runner\data\log\gitflic-runner1-servicelog.log' `
    -NoStart
```

## 3. Отладка запуска jar через сервис в консоли 
```
.\service4jar.exe 'C:\source\gitflic-runner\service4jar\gitflic-runner.conf' --console
```

## 4. Запуск службы
```
.\Manage-JarService.ps1 start -ServiceName MyService
.\Manage-JarService.ps1 status -ServiceName MyService
```
После настройки проверить и поменять в случае необходимости пользователя под которым работает служба и режим автозапуска.


## 5. Как менять параметры после установки
Три сценария, все без пересборки:
### (а) поменять часть параметров: правим .conf и перезапускаем - обёртка читает конфиг на OnStart
notepad 'C:\Program Files\service4jar\MyService.conf'
.\Manage-JarService.ps1 restart -ServiceName MyService

### (б) перегенерировать конфиг/службу целиком из новых параметров
.\Manage-JarService.ps1 install -ServiceName MyService -Java ... -Jar ... -AppArgs '...' -Force

### (в) разовые аргументы на один запуск, через SCM (в конфиг не попадают)
sc.exe start MyService --server.port=9090


Про (в): аргументы приходят в OnStart(string[] startArgs) и добавляются в конец команды java. Только учтите: они действуют только на этот старт — при автозапуске и при перезапуске по политике их не будет. Поэтому всё, что должно быть постоянно, — в appArgs. И передачу аргументов через sc start на своей ОС проверьте вручную: поведение SCM с произвольными строками не гарантировано.

## 6. Диагностика
```
.\Manage-JarService.ps1 status -ServiceName MyService
Get-Content 'C:\app\logs\MyService.log' -Tail 50 -Encoding UTF8
Get-Content 'C:\app\logs\MyService.log' -Tail 50 -Wait          # смотреть в реальном времени
sc.exe queryex MyService                                         # состояние + PID
```

