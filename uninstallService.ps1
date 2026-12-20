param(
    [Parameter(Mandatory=$true)]
    [string]$ServiceName
)


.\Manage-JarService.ps1 uninstall -ServiceName $ServiceName