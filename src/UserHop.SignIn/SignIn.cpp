// UserHop's credential provider, loaded by LogonUI. When the UserHop worker sends the console to the sign-in
// screen to sign an account in, it offers that account's credentials once, over a named pipe that only SYSTEM
// can open. The worker names the pipe, and itself, in a key that only administrators and SYSTEM can change.
// This provider takes the credentials and signs in at once. Without such a request it offers nothing, and the sign-in screen is unchanged. Any failure counts as no
// request: a fault here would break every sign-in.
#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <ntstatus.h>
#define SECURITY_WIN32
#include <security.h>
#include <ntsecapi.h>
#include <credentialprovider.h>
#include <new>
#include <wchar.h>
#include <wctype.h>

// {D42DEC71-630B-4532-A4AF-2C4570016ACC}, also in AutoSignIn.cs.
static const CLSID CLSID_UserHopSignIn = { 0xd42dec71, 0x630b, 0x4532, { 0xa4, 0xaf, 0x2c, 0x45, 0x70, 0x01, 0x6a, 0xcc } };

// The request's format, also in SignInRequest.cs: this header, then the domain, user name and password in
// UTF-16 without terminators. Lengths are in UTF-16 code units. Once the provider has handed the credentials
// to Windows, it answers with one byte, Accepted; if the worker no longer waits for that, it hands over nothing.
static const wchar_t PipeKey[] = L"SOFTWARE\\UserHop\\SignIn";
static const wchar_t PipePrefix[] = L"UserHop.SignIn.";
static const UINT32 RequestMagic = 0x31534855; // "UHS1"
static const BYTE Accepted = 1;
static const DWORD ReadTimeoutMs = 2000;

// The worker stops waiting after 30 seconds, so a request LogonUI hasn't used by then isn't used later.
static const ULONGLONG RequestLifetimeMs = 30000;
#pragma pack(push, 1)
struct RequestHeader
{
    UINT32 magic;
    UINT16 domainLength;
    UINT16 userLength;
    UINT16 passwordLength;
    UINT16 reserved;
};
#pragma pack(pop)

static LONG g_objects = 0;
static LONG g_locks = 0;

// Keeps the pipe open until the credentials are handed to Windows, to answer then.
struct Request
{
    wchar_t domain[256];
    wchar_t user[257];
    wchar_t password[513];
    HANDLE pipe;
    ULONGLONG received;
    bool present;

    bool IsCurrent() const { return present && GetTickCount64() - received < RequestLifetimeMs; }

    void Clear()
    {
        if (pipe)
        {
            CloseHandle(pipe);
        }

        SecureZeroMemory(this, sizeof(*this));
    }
};

static HRESULT DuplicateString(PCWSTR source, PWSTR* copy)
{
    size_t bytes = (wcslen(source) + 1) * sizeof(wchar_t);
    *copy = static_cast<PWSTR>(CoTaskMemAlloc(bytes));
    if (!*copy)
    {
        return E_OUTOFMEMORY;
    }

    memcpy(*copy, source, bytes);
    return S_OK;
}

// The worker's offer: a pipe with a random name, so no program can create it first, and the process that
// created it. The key's value is the name, UserHop.SignIn. and 32 hex digits, then "|", the process ID and "|",
// its creation time as a FILETIME, both decimal. Checking both keeps a process that reuses the ID of a worker
// that stopped from serving a leftover name.
struct Offer
{
    wchar_t path[96];
    DWORD serverId;
    FILETIME serverCreated;
};

static bool ReadNumber(PCWSTR start, wchar_t terminator, unsigned long long* number)
{
    wchar_t* end;
    if (!iswdigit(*start))
    {
        return false;
    }

    *number = wcstoull(start, &end, 10);
    return *end == terminator;
}

static bool ReadOffer(Offer& offer)
{
    wchar_t value[128];
    DWORD size = sizeof(value);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, PipeKey, L"Pipe", RRF_RT_REG_SZ, nullptr, value, &size) != ERROR_SUCCESS)
    {
        return false;
    }

    size_t prefixLength = ARRAYSIZE(PipePrefix) - 1;
    size_t nameLength = prefixLength + 32;
    if (wcsncmp(value, PipePrefix, prefixLength) != 0 || wcslen(value) <= nameLength || value[nameLength] != L'|')
    {
        return false;
    }

    for (size_t i = prefixLength; i < nameLength; i++)
    {
        if (!iswxdigit(value[i]))
        {
            return false;
        }
    }

    PCWSTR id = value + nameLength + 1;
    PCWSTR created = wcschr(id, L'|');
    unsigned long long serverId;
    unsigned long long serverCreated;
    if (!created || !ReadNumber(id, L'|', &serverId) || serverId == 0 || serverId > MAXDWORD || !ReadNumber(created + 1, L'\0', &serverCreated))
    {
        return false;
    }

    value[nameLength] = L'\0';
    offer.serverId = static_cast<DWORD>(serverId);
    offer.serverCreated.dwLowDateTime = static_cast<DWORD>(serverCreated);
    offer.serverCreated.dwHighDateTime = static_cast<DWORD>(serverCreated >> 32);
    return swprintf_s(offer.path, ARRAYSIZE(offer.path), L"\\\\.\\pipe\\%s", value) > 0;
}

// "Interactive logon: Require Windows Hello for Business or smart card". Windows refuses password logons then
// anyway; checking first keeps the provider from trying.
static bool RequiresSmartCardOrHello()
{
    DWORD value = 0;
    DWORD size = sizeof(value);
    return RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System", L"scforceoption", RRF_RT_REG_DWORD, nullptr, &value, &size) == ERROR_SUCCESS
        && value == 1;
}

static bool IsInConsoleSession()
{
    DWORD session;
    return ProcessIdToSessionId(GetCurrentProcessId(), &session) && session == WTSGetActiveConsoleSessionId();
}

static bool EqualsIgnoringCase(PCWSTR first, int firstLength, PCWSTR second)
{
    return CompareStringOrdinal(first, firstLength, second, -1, TRUE) == CSTR_EQUAL;
}

// The pipe's server must be the process the offer names, and the installed UserHop running elevated:
// UserHop.exe or UserHopW.exe in the directory install recorded, which only administrators can change.
static bool IsInstalledUserHop(HANDLE pipe, const Offer& offer)
{
    wchar_t directory[MAX_PATH];
    DWORD size = sizeof(directory);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\UserHop", L"InstallDirectory", RRF_RT_REG_SZ, nullptr, directory, &size) != ERROR_SUCCESS)
    {
        return false;
    }

    int directoryLength = static_cast<int>(wcslen(directory));
    while (directoryLength > 0 && directory[directoryLength - 1] == L'\\')
    {
        directoryLength--;
    }

    ULONG serverId;
    if (directoryLength == 0 || !GetNamedPipeServerProcessId(pipe, &serverId) || serverId != offer.serverId)
    {
        return false;
    }

    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, serverId);
    if (!process)
    {
        return false;
    }

    bool trusted = false;
    wchar_t image[MAX_PATH * 2];
    DWORD imageLength = ARRAYSIZE(image);
    HANDLE token;
    FILETIME created, exited, kernel, user;
    if (GetProcessTimes(process, &created, &exited, &kernel, &user)
        && CompareFileTime(&created, &offer.serverCreated) == 0
        && QueryFullProcessImageNameW(process, 0, image, &imageLength)
        && OpenProcessToken(process, TOKEN_QUERY, &token))
    {
        TOKEN_ELEVATION elevation{};
        DWORD returned;
        bool elevated = GetTokenInformation(token, TokenElevation, &elevation, sizeof(elevation), &returned) && elevation.TokenIsElevated;
        CloseHandle(token);

        PCWSTR fileName = wcsrchr(image, L'\\');
        trusted = elevated
            && fileName
            && static_cast<int>(fileName - image) == directoryLength
            && EqualsIgnoringCase(image, directoryLength, directory)
            && (EqualsIgnoringCase(fileName + 1, -1, L"UserHop.exe") || EqualsIgnoringCase(fileName + 1, -1, L"UserHopW.exe"));
    }

    CloseHandle(process);
    return trusted;
}

// Reads or writes all of the buffer before the deadline.
static bool Transfer(HANDLE pipe, void* buffer, DWORD size, bool write, ULONGLONG deadline)
{
    OVERLAPPED overlapped{};
    overlapped.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!overlapped.hEvent)
    {
        return false;
    }

    BYTE* bytes = static_cast<BYTE*>(buffer);
    DWORD total = 0;
    bool ok = true;
    while (ok && total < size)
    {
        ResetEvent(overlapped.hEvent);
        DWORD transferred = 0;
        BOOL started = write ? WriteFile(pipe, bytes + total, size - total, nullptr, &overlapped) : ReadFile(pipe, bytes + total, size - total, nullptr, &overlapped);
        if (!started && GetLastError() != ERROR_IO_PENDING)
        {
            ok = false;
            break;
        }

        ULONGLONG now = GetTickCount64();
        DWORD wait = now >= deadline ? 0 : static_cast<DWORD>(deadline - now);
        if (WaitForSingleObject(overlapped.hEvent, wait) != WAIT_OBJECT_0)
        {
            CancelIoEx(pipe, &overlapped);
            GetOverlappedResult(pipe, &overlapped, &transferred, TRUE);
            ok = false;
            break;
        }

        ok = GetOverlappedResult(pipe, &overlapped, &transferred, FALSE) && transferred > 0;
        total += transferred;
    }

    CloseHandle(overlapped.hEvent);
    return ok;
}

static bool ReadString(HANDLE pipe, wchar_t* destination, size_t capacity, UINT16 length, ULONGLONG deadline)
{
    if (length == 0 || length >= capacity)
    {
        return false;
    }

    destination[length] = L'\0';
    return Transfer(pipe, destination, length * sizeof(wchar_t), false, deadline);
}

// Only from the console's own sign-in screen. SECURITY_IDENTIFICATION keeps the server from acting as SYSTEM.
static void ReceiveRequest(Request& request)
{
    request.Clear();
    Offer offer{};
    if (!IsInConsoleSession() || RequiresSmartCardOrHello() || !ReadOffer(offer))
    {
        return;
    }

    HANDLE pipe = CreateFileW(offer.path, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
    if (pipe == INVALID_HANDLE_VALUE)
    {
        return;
    }

    request.pipe = pipe;
    request.received = GetTickCount64();
    ULONGLONG deadline = request.received + ReadTimeoutMs;
    RequestHeader header{};
    request.present = IsInstalledUserHop(pipe, offer)
        && Transfer(pipe, &header, sizeof(header), false, deadline)
        && header.magic == RequestMagic
        && ReadString(pipe, request.domain, ARRAYSIZE(request.domain), header.domainLength, deadline)
        && ReadString(pipe, request.user, ARRAYSIZE(request.user), header.userLength, deadline)
        && ReadString(pipe, request.password, ARRAYSIZE(request.password), header.passwordLength, deadline);
    if (!request.present)
    {
        request.Clear();
    }
}

static void PackString(PCWSTR source, BYTE*& cursor, const BYTE* base, UNICODE_STRING& packed)
{
    USHORT bytes = static_cast<USHORT>(wcslen(source) * sizeof(wchar_t));
    memcpy(cursor, source, bytes);
    packed.Length = bytes;
    packed.MaximumLength = bytes;
    packed.Buffer = reinterpret_cast<PWSTR>(cursor - base);
    cursor += bytes;
}

// Negotiate's ID is often 0, so success is returned separately.
static bool LookupNegotiatePackage(ULONG* package)
{
    HANDLE lsa;
    if (LsaConnectUntrusted(&lsa) != STATUS_SUCCESS)
    {
        return false;
    }

    char name[] = NEGOSSP_NAME_A;
    LSA_STRING packageName{ static_cast<USHORT>(strlen(name)), static_cast<USHORT>(sizeof(name)), name };
    bool found = LsaLookupAuthenticationPackage(lsa, &packageName, package) == STATUS_SUCCESS;
    LsaDeregisterLogonProcess(lsa);
    return found;
}

// Packs the request for LogonUI and clears it: it's used once, and only while the worker still waits.
static HRESULT Serialize(Request& request, CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization)
{
    if (!request.IsCurrent())
    {
        request.Clear();
        return E_UNEXPECTED;
    }

    ULONG package = 0;
    bool found = LookupNegotiatePackage(&package);
    DWORD size = static_cast<DWORD>(sizeof(KERB_INTERACTIVE_UNLOCK_LOGON)
        + (wcslen(request.domain) + wcslen(request.user) + wcslen(request.password)) * sizeof(wchar_t));
    auto logon = static_cast<KERB_INTERACTIVE_UNLOCK_LOGON*>(CoTaskMemAlloc(size));
    if (!logon || !found)
    {
        CoTaskMemFree(logon);
        request.Clear();
        return E_FAIL;
    }

    ZeroMemory(logon, size);
    logon->Logon.MessageType = KerbInteractiveLogon;
    BYTE* base = reinterpret_cast<BYTE*>(logon);
    BYTE* cursor = base + sizeof(KERB_INTERACTIVE_UNLOCK_LOGON);
    PackString(request.domain, cursor, base, logon->Logon.LogonDomainName);
    PackString(request.user, cursor, base, logon->Logon.UserName);
    PackString(request.password, cursor, base, logon->Logon.Password);
    BYTE accepted = Accepted;
    bool answered = Transfer(request.pipe, &accepted, sizeof(accepted), true, GetTickCount64() + ReadTimeoutMs);
    request.Clear();
    if (!answered)
    {
        SecureZeroMemory(logon, size);
        CoTaskMemFree(logon);
        return E_FAIL;
    }

    serialization->ulAuthenticationPackage = package;
    serialization->clsidCredentialProvider = CLSID_UserHopSignIn;
    serialization->rgbSerialization = base;
    serialization->cbSerialization = size;
    return S_OK;
}

class Provider;

class Credential final : public ICredentialProviderCredential
{
    LONG _references = 1;
    Provider* _provider;

public:
    explicit Credential(Provider* provider);
    ~Credential();

    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_references); }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        LONG references = InterlockedDecrement(&_references);
        if (references == 0)
        {
            delete this;
        }

        return references;
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** object) override
    {
        if (!object)
        {
            return E_POINTER;
        }

        if (riid == IID_IUnknown || riid == IID_ICredentialProviderCredential)
        {
            *object = static_cast<ICredentialProviderCredential*>(this);
            AddRef();
            return S_OK;
        }

        *object = nullptr;
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP Advise(ICredentialProviderCredentialEvents*) override { return S_OK; }
    IFACEMETHODIMP UnAdvise() override { return S_OK; }

    IFACEMETHODIMP SetSelected(BOOL* autoLogon) override
    {
        if (!autoLogon)
        {
            return E_POINTER;
        }

        *autoLogon = TRUE;
        return S_OK;
    }

    IFACEMETHODIMP SetDeselected() override { return S_OK; }

    IFACEMETHODIMP GetFieldState(DWORD, CREDENTIAL_PROVIDER_FIELD_STATE* state, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* interactiveState) override
    {
        if (!state || !interactiveState)
        {
            return E_POINTER;
        }

        *state = CPFS_DISPLAY_IN_BOTH;
        *interactiveState = CPFIS_NONE;
        return S_OK;
    }

    IFACEMETHODIMP GetStringValue(DWORD, PWSTR* value) override { return value ? DuplicateString(L"UserHop", value) : E_POINTER; }
    IFACEMETHODIMP GetBitmapValue(DWORD, HBITMAP*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetCheckboxValue(DWORD, BOOL*, PWSTR*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetSubmitButtonValue(DWORD, DWORD*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetComboBoxValueCount(DWORD, DWORD*, DWORD*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetComboBoxValueAt(DWORD, DWORD, PWSTR*) override { return E_NOTIMPL; }
    IFACEMETHODIMP SetStringValue(DWORD, PCWSTR) override { return E_NOTIMPL; }
    IFACEMETHODIMP SetCheckboxValue(DWORD, BOOL) override { return E_NOTIMPL; }
    IFACEMETHODIMP SetComboBoxSelectedValue(DWORD, DWORD) override { return E_NOTIMPL; }
    IFACEMETHODIMP CommandLinkClicked(DWORD) override { return E_NOTIMPL; }

    IFACEMETHODIMP GetSerialization(
        CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* response,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization,
        PWSTR* statusText,
        CREDENTIAL_PROVIDER_STATUS_ICON* statusIcon) override;

    IFACEMETHODIMP ReportResult(NTSTATUS, NTSTATUS, PWSTR* statusText, CREDENTIAL_PROVIDER_STATUS_ICON* statusIcon) override
    {
        if (statusText)
        {
            *statusText = nullptr;
        }

        if (statusIcon)
        {
            *statusIcon = CPSI_NONE;
        }

        return S_OK;
    }
};

class Provider final : public ICredentialProvider
{
    LONG _references = 1;
    Request _request{};

public:
    Provider() { InterlockedIncrement(&g_objects); }

    ~Provider()
    {
        _request.Clear();
        InterlockedDecrement(&g_objects);
    }

    Request& PendingRequest() { return _request; }

    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_references); }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        LONG references = InterlockedDecrement(&_references);
        if (references == 0)
        {
            delete this;
        }

        return references;
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** object) override
    {
        if (!object)
        {
            return E_POINTER;
        }

        if (riid == IID_IUnknown || riid == IID_ICredentialProvider)
        {
            *object = static_cast<ICredentialProvider*>(this);
            AddRef();
            return S_OK;
        }

        *object = nullptr;
        return E_NOINTERFACE;
    }

    // Signing in only: never unlocking a session or answering a credential prompt.
    IFACEMETHODIMP SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario, DWORD) override
    {
        if (scenario != CPUS_LOGON)
        {
            return E_NOTIMPL;
        }

        ReceiveRequest(_request);
        return S_OK;
    }

    IFACEMETHODIMP SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION*) override { return E_NOTIMPL; }
    IFACEMETHODIMP Advise(ICredentialProviderEvents*, UINT_PTR) override { return S_OK; }
    IFACEMETHODIMP UnAdvise() override { return S_OK; }

    IFACEMETHODIMP GetFieldDescriptorCount(DWORD* count) override
    {
        if (!count)
        {
            return E_POINTER;
        }

        *count = 1;
        return S_OK;
    }

    IFACEMETHODIMP GetFieldDescriptorAt(DWORD index, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** descriptor) override
    {
        if (!descriptor)
        {
            return E_POINTER;
        }

        *descriptor = nullptr;
        if (index != 0)
        {
            return E_INVALIDARG;
        }

        auto field = static_cast<CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*>(CoTaskMemAlloc(sizeof(CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR)));
        if (!field)
        {
            return E_OUTOFMEMORY;
        }

        ZeroMemory(field, sizeof(*field));
        field->cpft = CPFT_LARGE_TEXT;
        HRESULT result = DuplicateString(L"UserHop", &field->pszLabel);
        if (FAILED(result))
        {
            CoTaskMemFree(field);
            return result;
        }

        *descriptor = field;
        return S_OK;
    }

    IFACEMETHODIMP GetCredentialCount(DWORD* count, DWORD* defaultIndex, BOOL* autoLogonWithDefault) override
    {
        if (!count || !defaultIndex || !autoLogonWithDefault)
        {
            return E_POINTER;
        }

        if (!_request.IsCurrent())
        {
            _request.Clear();
        }

        *count = _request.present ? 1 : 0;
        *defaultIndex = _request.present ? 0 : CREDENTIAL_PROVIDER_NO_DEFAULT;
        *autoLogonWithDefault = _request.present ? TRUE : FALSE;
        return S_OK;
    }

    IFACEMETHODIMP GetCredentialAt(DWORD index, ICredentialProviderCredential** credential) override
    {
        if (!credential)
        {
            return E_POINTER;
        }

        *credential = nullptr;
        if (index != 0 || !_request.present)
        {
            return E_INVALIDARG;
        }

        *credential = new (std::nothrow) Credential(this);
        return *credential ? S_OK : E_OUTOFMEMORY;
    }
};

Credential::Credential(Provider* provider) : _provider(provider)
{
    _provider->AddRef();
    InterlockedIncrement(&g_objects);
}

Credential::~Credential()
{
    _provider->Release();
    InterlockedDecrement(&g_objects);
}

IFACEMETHODIMP Credential::GetSerialization(
    CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* response,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization,
    PWSTR* statusText,
    CREDENTIAL_PROVIDER_STATUS_ICON* statusIcon)
{
    if (!response || !serialization || !statusText || !statusIcon)
    {
        return E_POINTER;
    }

    *statusText = nullptr;
    *statusIcon = CPSI_NONE;
    *response = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
    HRESULT result = Serialize(_provider->PendingRequest(), serialization);
    if (SUCCEEDED(result))
    {
        *response = CPGSR_RETURN_CREDENTIAL_FINISHED;
    }

    return result;
}

class Factory final : public IClassFactory
{
    LONG _references = 1;

public:
    Factory() { InterlockedIncrement(&g_objects); }
    ~Factory() { InterlockedDecrement(&g_objects); }

    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_references); }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        LONG references = InterlockedDecrement(&_references);
        if (references == 0)
        {
            delete this;
        }

        return references;
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** object) override
    {
        if (!object)
        {
            return E_POINTER;
        }

        if (riid == IID_IUnknown || riid == IID_IClassFactory)
        {
            *object = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }

        *object = nullptr;
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** object) override
    {
        if (!object)
        {
            return E_POINTER;
        }

        *object = nullptr;
        if (outer)
        {
            return CLASS_E_NOAGGREGATION;
        }

        auto provider = new (std::nothrow) Provider();
        if (!provider)
        {
            return E_OUTOFMEMORY;
        }

        HRESULT result = provider->QueryInterface(riid, object);
        provider->Release();
        return result;
    }

    IFACEMETHODIMP LockServer(BOOL lock) override
    {
        if (lock)
        {
            InterlockedIncrement(&g_locks);
        }
        else
        {
            InterlockedDecrement(&g_locks);
        }

        return S_OK;
    }
};

STDAPI DllCanUnloadNow()
{
    return g_objects == 0 && g_locks == 0 ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void** object)
{
    if (!object)
    {
        return E_POINTER;
    }

    *object = nullptr;
    if (clsid != CLSID_UserHopSignIn)
    {
        return CLASS_E_CLASSNOTAVAILABLE;
    }

    auto factory = new (std::nothrow) Factory();
    if (!factory)
    {
        return E_OUTOFMEMORY;
    }

    HRESULT result = factory->QueryInterface(riid, object);
    factory->Release();
    return result;
}
