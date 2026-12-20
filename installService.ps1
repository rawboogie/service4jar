# Описание параметров в ServiceName.conf


.\Manage-JarService.ps1 install -ServiceName MyApp `
    -Java 'C:\Program Files\Java\jre1.8.0_401\bin\java.exe' `
    -Jar  'C:\app\app.jar' `
    -JvmArgs '-Xms256m -Xmx512m -Dfile.encoding=UTF-8' `
    -AppArgs '--server.port=8080 --spring.profiles.active=prod' `
    -EnvVars 'APP_ENV=prod','TZ=Europe/Moscow' `
    -LogFile 'C:\app\logs\myapp.log' `
    -NoStart