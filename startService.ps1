param(
    [Parameter(Mandatory=$true)]
    [string]$ServiceName
)


.\Manage-JarService.ps1 start -ServiceName $ServiceName
.\Manage-JarService.ps1 status -ServiceName $ServiceName