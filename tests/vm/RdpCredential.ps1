# Remote Desktop's saved credential for a VM, written through the Credential Manager API rather than
# cmdkey, so the password never appears on a command line. Kept for this logon session only. Dot-source it.
Add-Type -Namespace VmTests -Name CredentialStore -MemberDefinition @'
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct Credential {
    public int Flags, Type;
    public string TargetName, Comment;
    public long LastWritten;
    public int CredentialBlobSize;
    public IntPtr CredentialBlob;
    public int Persist, AttributeCount;
    public IntPtr Attributes;
    public string TargetAlias, UserName;
}
[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CredWrite(ref Credential credential, int flags);
[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CredDelete(string target, int type, int flags);
'@

$GenericCredential = 1
$SessionPersistence = 1

function Save-RdpCredential([string]$RemoteName, [string]$UserName, [securestring]$Password) {
    $blob = [Runtime.InteropServices.Marshal]::SecureStringToCoTaskMemUnicode($Password)
    try {
        $credential = New-Object VmTests.CredentialStore+Credential
        $credential.Type = $GenericCredential
        $credential.TargetName = "TERMSRV/$RemoteName"
        $credential.UserName = $UserName
        $credential.CredentialBlob = $blob
        $credential.CredentialBlobSize = $Password.Length * 2
        $credential.Persist = $SessionPersistence
        if (-not [VmTests.CredentialStore]::CredWrite([ref]$credential, 0)) { throw New-Object ComponentModel.Win32Exception }
    }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeCoTaskMemUnicode($blob) }
}

function Remove-RdpCredential([string]$RemoteName) {
    $null = [VmTests.CredentialStore]::CredDelete("TERMSRV/$RemoteName", $GenericCredential, 0)
}
