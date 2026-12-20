# service4jar

Сервис обеспечивает установку .jar файла как службы windows.

Данный набор включает в себя возможности по инсталляции, управлению, удалению установленной службы.

Установка через `sc.exe create ... binPath= "java.exe -jar app.jar"` не сработает: SCM (Service Control Manager) требует, чтобы процесс-служба в течение 30 секунд вызвал StartServiceCtrlDispatcher и далее отвечал на управляющие запросы.


Настоящая служба требует бинарника, умеющего говорить с SCM. Отсюда это решение.


С одной стороны запуск и контроль состояния jar процесса, с другой взаимодействие с SCM.


Бинарник написан на C# т.к. компилятор уже есть в актуальных версиях ОС и не требуется дополнительных зависимостей для сборки.

## 1. Настройка

Склонировав текущий репозиторий запускаем build.ps1, должен собраться service4jar.exe.

Создаем папку для размещения на сервере, где планируется установка службы.

`New-Item -ItemType Directory 'C:\service4jar' -Force`

Кладем туда service4jar.exe, шаблон ServiceName.conf и *.ps1 скрипты из текущего репозитория.

Переименовываем и заполняем ServiceName.conf под запуск своего jar файла.

## 2. Регистрации службы
Описание параметров находится в шаблоне конфига `ServiceName.conf`
```
.\Manage-JarService.ps1 install -ServiceName MyService `
    -Java 'C:\Program Files\Java\jre1.8.0_401\bin\java.exe' `
    -Jar  'C:\app\app.jar' `
    -JvmArgs '-Xms256m -Xmx512m -Dfile.encoding=UTF-8' `
    -AppArgs '--server.port=8080 --spring.profiles.active=prod' `
    -EnvVars 'APP_ENV=prod','TZ=Europe/Moscow' `
    -LogFile 'C:\app\logs\MyService.log' `
    -NoStart
```

## 3. Отладка запуска jar через сервис в консоли 
```
.\service4jar.exe 'C:\Program Files\service4jar\MyService.conf' --console
```

## 4. Запуск службы
```
.\Manage-JarService.ps1 start -ServiceName MyService
.\Manage-JarService.ps1 status -ServiceName MyService
```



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


## 6. Пример настройки раннера для Gitflic

[README-runner.md](README-runner.md)
