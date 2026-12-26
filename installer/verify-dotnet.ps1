param([Parameter(Mandatory = $true)][string]$Path)

# 仅用于安装向导核验微软官方 .NET 运行时安装包的 Authenticode 数字签名。
# 返回 0 表示签名有效且由 Microsoft Corporation 签发并具备代码签名用途；其他值均为失败。
try {
    $sig = Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop
    if ($sig.Status -ne 'Valid') { exit 2 }
    $cert = $sig.SignerCertificate
    if ($null -eq $cert) { exit 3 }
    if ($cert.Subject -notmatch 'Microsoft Corporation') { exit 4 }
    $eku = @($cert.EnhancedKeyUsageList | ForEach-Object { $_.ObjectId })
    if (($eku -notcontains '1.3.6.1.5.5.7.3.3') -and ($eku -notcontains '1.3.6.1.4.1.311.10.3.1')) { exit 5 }
    exit 0
}
catch {
    exit 6
}
