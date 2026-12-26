using Microsoft.Win32;
using System.Diagnostics;
using System.IO.Compression;
using System.ServiceProcess;

namespace Ccs3ClientAppBootstrapWindowsServiceInstaller;

internal class Program {
    private static readonly string _ccs3ClientAppBootstrapWindowsServiceExecutableFileName = "Ccs3ClientAppBootstrapWindowsService.exe";
    private static readonly string _ccs3ClientAppBootstrapWindowsServiceName = "Ccs3ClientAppBootstrapWindowsService";
    private static readonly string _ccs3ClientAppWindowsServiceName = "Ccs3ClientAppWindowsService";
    private static CommandLineParams cmdParams;

    static async Task<int> Main(string[] args) {
        if (!Environment.IsPrivilegedProcess) {
            ShowNotPrivilegedNotice();
        }

        if (args.Length == 0 || args[0] == "--help") {
            ShowUsage();
            return 0;
        }

        cmdParams = ParseCommandLine(args);
        if (cmdParams.UnknownParameters is not null) {
            string unknownParameterNames = string.Join(" ; ", cmdParams.UnknownParameters);
            Console.WriteLine("Error: Unknown parameters: {0}", unknownParameterNames);
            return (int)ExitCode.UnknownParameterFound;
        }
        SetDefaultCommandLineParamValues(cmdParams);

        if (!cmdParams.Uninstall) {
            return await Install();
        } else {
            int uninstallExitCode = await Uninstall();
            Console.WriteLine("Uninstalled");
            return uninstallExitCode;
        }
    }

    private static async Task<int> Uninstall() {
        Console.WriteLine("Stopping CCS3 services...");
        StopClientAppServices();

        Console.WriteLine("Unregistering CCS3 services...");
        ExecutionResult unregisterBootstrapServiceResult = UnregisterService(_ccs3ClientAppBootstrapWindowsServiceName);
        ExecutionResult unregisterClientAppServiceResult = UnregisterService(_ccs3ClientAppWindowsServiceName);

        Console.WriteLine("Removing environment variables...");
        Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_STATIC_FILES_SERVICE_BASE_URL, null, EnvironmentVariableTarget.Machine);
        Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_PC_CONNECTOR_SERVICE_BASE_URL, null, EnvironmentVariableTarget.Machine);
        Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_CLIENT_APP_WINDOWS_SERVICE_LOCAL_BASE_URL, null, EnvironmentVariableTarget.Machine);
        Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_CERTIFICATE_AUTHORITY_ISSUER_CERTIFICATE_THUMBPRINT, null, EnvironmentVariableTarget.Machine);
        Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_PC_CONNECTOR_SERVICE_CERTIFICATE_THUMBPRINT, null, EnvironmentVariableTarget.Machine);

        Console.WriteLine("Restoring Windows Task Manager...");
        using var localMachineRegKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default);
        using var taskMgrKey = localMachineRegKey.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.None);
        taskMgrKey.SetValue("Debugger", string.Empty);

        return (int)ExitCode.Success;
    }

    private static async Task<int> Install() {
        List<ExecutionResultWithName> exResults = new();

        if (cmdParams.SkipServices) {
            Console.WriteLine("Skipping stopping services as requested by command line parameter --skip-services");
        } else {
            ExecutionResult stopClientAppServicesResult = StopClientAppServices();
            exResults.Add(new ExecutionResultWithName { Name = "StopClientAppServices", ExecutionResult = stopClientAppServicesResult });
        }

        string targetFolder = GetTargetBootstrapServiceFolder(cmdParams.InstallFolder);
        CreateTargetFolder(targetFolder);

        await ExtractBootstrapServiceZipAsync(cmdParams.ContentFilePath, targetFolder, cmdParams.StaticFilesServiceBaseUrl);

        if (cmdParams.SkipServices) {
            Console.WriteLine("Skipping service unregistration as requested by command line parameter --skip-services");
        } else {
            ExecutionResult unregisterServiceResult = UnregisterService(_ccs3ClientAppBootstrapWindowsServiceName);
            exResults.Add(new ExecutionResultWithName { Name = $"UnregisterService {_ccs3ClientAppBootstrapWindowsServiceName}", ExecutionResult = unregisterServiceResult });
        }

        if (cmdParams.SkipServices) {
            Console.WriteLine("Skipping service registration as requested by command line parameter --skip-services");
        } else {
            string fullBootstrapServiceExecutableFilePath = Path.Combine(targetFolder, _ccs3ClientAppBootstrapWindowsServiceExecutableFileName);
            ExecutionResult registerBootstrapAsServiceResult = RegisterBootstrapExecutableAsService(fullBootstrapServiceExecutableFilePath);
            exResults.Add(new ExecutionResultWithName { Name = "RegisterBootstrapExecutableAsService", ExecutionResult = registerBootstrapAsServiceResult });
        }

        if (cmdParams.SkipServices) {
            Console.WriteLine("Skipping service restart configuration as requested by command line parameter --skip-services");
        } else {
            ExecutionResult configureRestartsResult = ConfigureBootstrapServiceRestartsOnFailure();
            exResults.Add(new ExecutionResultWithName { Name = "ConfigureBootstrapServiceRestartsOnFailure", ExecutionResult = configureRestartsResult });
        }

        SetEnvironmentVariables(
            cmdParams.StaticFilesServiceBaseUrl,
            cmdParams.PcConnectorServiceBaseUrl,
            cmdParams.ClientAppWindowsServiceLocalBaseUrl,
            cmdParams.CertificateAuthorityIssuerCertificateThumbprint,
            cmdParams.PcConnectorServiceCertificateThumbprint
        );

        Console.WriteLine();

        List<ExecutionResultWithName> failureExecutions = exResults.Where(res => !res.ExecutionResult.Success).ToList();
        if (failureExecutions.Count > 0) {
            Console.WriteLine("--------------------");
            Console.WriteLine("Warnings:");
            foreach (ExecutionResultWithName result in failureExecutions) {
                Console.WriteLine();
                Console.WriteLine("Name: {0}", result.Name);
                Console.WriteLine("Message: {0}", result.ExecutionResult.ErrorMessage + " " + result.ExecutionResult.Message);
            }
            Console.WriteLine("--------------------");
        }

        Console.WriteLine("Installation finished. You can delete the installer files and restart.");
        return (int)ExitCode.Success;
    }

    private static void SetEnvironmentVariables(
        string? staticFilesServiceBaseUrl,
        string? pcConnectorServiceBaseUrl,
        string? clientAppServiceLocalBaseUrl,
        string? certificateAuthorityIssuerCertificateThumbprint,
        string? pcConnectorServiceCertificateThumbprint
    ) {
        if (!string.IsNullOrWhiteSpace(staticFilesServiceBaseUrl)) {
            Console.WriteLine("Setting environment variable {0} to '{1}'", Ccs3EnvironmentVariableNames.CCS3_STATIC_FILES_SERVICE_BASE_URL, staticFilesServiceBaseUrl);
            Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_STATIC_FILES_SERVICE_BASE_URL, staticFilesServiceBaseUrl, EnvironmentVariableTarget.Machine);
        }
        if (!string.IsNullOrWhiteSpace(pcConnectorServiceBaseUrl)) {
            Console.WriteLine("Setting environment variable {0} to '{1}'", Ccs3EnvironmentVariableNames.CCS3_PC_CONNECTOR_SERVICE_BASE_URL, pcConnectorServiceBaseUrl);
            Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_PC_CONNECTOR_SERVICE_BASE_URL, pcConnectorServiceBaseUrl, EnvironmentVariableTarget.Machine);
        }
        if (!string.IsNullOrWhiteSpace(clientAppServiceLocalBaseUrl)) {
            Console.WriteLine("Setting environment variable {0} to '{1}'", Ccs3EnvironmentVariableNames.CCS3_CLIENT_APP_WINDOWS_SERVICE_LOCAL_BASE_URL, clientAppServiceLocalBaseUrl);
            Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_CLIENT_APP_WINDOWS_SERVICE_LOCAL_BASE_URL, clientAppServiceLocalBaseUrl, EnvironmentVariableTarget.Machine);
        }
        if (!string.IsNullOrWhiteSpace(certificateAuthorityIssuerCertificateThumbprint)) {
            Console.WriteLine("Setting environment variable {0} to '{1}'", Ccs3EnvironmentVariableNames.CCS3_CERTIFICATE_AUTHORITY_ISSUER_CERTIFICATE_THUMBPRINT, certificateAuthorityIssuerCertificateThumbprint);
            Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_CERTIFICATE_AUTHORITY_ISSUER_CERTIFICATE_THUMBPRINT, certificateAuthorityIssuerCertificateThumbprint, EnvironmentVariableTarget.Machine);
        }
        if (!string.IsNullOrWhiteSpace(pcConnectorServiceCertificateThumbprint)) {
            Console.WriteLine("Setting environment variable {0} to '{1}'", Ccs3EnvironmentVariableNames.CCS3_PC_CONNECTOR_SERVICE_CERTIFICATE_THUMBPRINT, pcConnectorServiceCertificateThumbprint);
            Environment.SetEnvironmentVariable(Ccs3EnvironmentVariableNames.CCS3_PC_CONNECTOR_SERVICE_CERTIFICATE_THUMBPRINT, pcConnectorServiceCertificateThumbprint, EnvironmentVariableTarget.Machine);
        }
    }

    private static string GetTargetBootstrapServiceFolder(string? preferredFolder) {
        if (!string.IsNullOrWhiteSpace(preferredFolder)) {
            return preferredFolder;
        }
        string programFilesPath = Environment.ExpandEnvironmentVariables("%ProgramFiles%");
        string bootstrapWindowsServicePath = Path.Combine(programFilesPath, "CCS3\\BootstrapWindowsService");
        return bootstrapWindowsServicePath;
    }
    private static void CreateTargetFolder(string targetFolder) {
        Console.WriteLine("Creating target folder '{0}'", targetFolder);
        Directory.CreateDirectory(targetFolder);
    }

    private static async Task ExtractBootstrapServiceZipAsync(string zipFilePath, string targetFolder, string staticFilesServiceBaseUrl) {
        Console.WriteLine("Extracting content of '{0}' to target folder '{1}'", zipFilePath, targetFolder);
        if (!File.Exists(zipFilePath)) {
            Console.WriteLine("File '{0}' does not exist. Will try to download it from static files service.", zipFilePath);
            var url = staticFilesServiceBaseUrl + "/" + Path.GetFileName(zipFilePath);
            Console.WriteLine("Trying to download from '{0}' to '{1}'", url, zipFilePath);
            try {
                int lastReportedPercentage = 0;
                IProgress<double> progress = new Progress<double>(percentage => {
                    int currentPercentage = (int)percentage;
                    int step = 1;
                    if (currentPercentage >= lastReportedPercentage + step) {
                        lastReportedPercentage = (currentPercentage / step) * step;
                        Console.Write("{0}%", lastReportedPercentage);
                    } else {
                        Console.Write(".");
                    }
                });
                Console.WriteLine("Donwload progress:");
                await new HttpDownloader().DownloadWithProgress(url, zipFilePath, progress, CancellationToken.None);
                Console.WriteLine();
                Console.WriteLine("Download from {0} completed", url);
            } catch (Exception ex) {
                Console.WriteLine("Error while downloading content from '{0}' to '{1}'. Will try local file. Error: {2}", url, zipFilePath, ex.Message);
            }
        }
        ZipFile.ExtractToDirectory(zipFilePath, targetFolder, true);
    }

    private static ExecutionResult StopClientAppServices() {
        ExecutionResult result = new() {
            Success = true,
        };
        List<string?> errorsMessages = new();

        ServiceController[] services = ServiceController.GetServices();

        ServiceController? clientAppService = services.FirstOrDefault(x => x.ServiceName == _ccs3ClientAppWindowsServiceName);
        if (clientAppService != null) {
            ExecutionResult er = StopService(clientAppService);
            if (er.Success is false) {
                result.Success = false;
                errorsMessages.Add(er.ErrorMessage);
            }
        }

        ServiceController? bootstrapService = services.FirstOrDefault(x => x.ServiceName == _ccs3ClientAppBootstrapWindowsServiceName);
        if (bootstrapService != null) {
            ExecutionResult er = StopService(bootstrapService);
            if (er.Success is false) {
                result.Success = false;
                errorsMessages.Add(er.ErrorMessage);
            }
        }

        if (result.Success is false) {
            errorsMessages = errorsMessages.Where(msg => !string.IsNullOrWhiteSpace(msg)).ToList();
            result.ErrorMessage = string.Join(" ; ", errorsMessages);
        }
        return result;
    }

    private static ExecutionResult StopService(ServiceController serviceController) {
        ExecutionResult executionResult = new();
        try {
            Console.WriteLine("Stopping service {0}. Service status: {1}", serviceController.ServiceName, serviceController.Status);
            if (serviceController.Status == ServiceControllerStatus.Running
                || serviceController.Status == ServiceControllerStatus.StartPending) {
                serviceController.Stop(true);
            }
            serviceController.WaitForStatus(ServiceControllerStatus.Stopped);
            executionResult.Success = true;
        } catch (Exception ex) {
            executionResult.Success = false;
            executionResult.ErrorMessage = string.Format("Error while stopping service {0}. Error: {1}", serviceController.ServiceName, ex.Message);
            Console.WriteLine(executionResult.ErrorMessage);
        }
        return executionResult;
    }

    private static ExecutionResult UnregisterService(string serviceName) {
        ExecutionResult result = new();

        ProcessStartInfo psi = new() {
            FileName = "sc.exe",
            Arguments = string.Format("delete \"{0}\"", serviceName)
        };
        Console.WriteLine("Unregistering '{0}' as service. Executing:", serviceName);
        Console.WriteLine("sc.exe {0}", psi.Arguments);
        using Process proc = Process.Start(psi)!;
        bool exitedNormally = proc.WaitForExit(TimeSpan.FromSeconds(5));
        if (exitedNormally && proc.ExitCode == 0) {
            result.Success = true;
        } else {
            result.Success = false;
            result.ErrorMessage = string.Format("Service {0} registration might not be completed. sc.exe exit code: {1}, sc.exe completed for less than 5 seconds: {2}", serviceName, proc.ExitCode, exitedNormally);
        }
        return result;
    }


    private static ExecutionResult RegisterBootstrapExecutableAsService(string fullBootstrapExecutableFilePath) {
        ExecutionResult result = new();
        ProcessStartInfo psi = new() {
            FileName = "sc.exe",
            Arguments = string.Format("create \"{0}\" DisplayName= \"CCS3 Client App Bootstrap Windows Service\" start= auto obj= LocalSystem binpath= \"{1}\"", _ccs3ClientAppBootstrapWindowsServiceName, fullBootstrapExecutableFilePath)
        };
        Console.WriteLine("Registering '{0}' as service. Executing:", fullBootstrapExecutableFilePath);
        Console.WriteLine("sc.exe {0}", psi.Arguments);
        using Process proc = Process.Start(psi)!;
        bool exitedNormally = proc.WaitForExit(TimeSpan.FromSeconds(5));
        if (exitedNormally && proc.ExitCode == 0) {
            result.Success = true;
        } else {
            result.Success = false;
            result.ErrorMessage = string.Format("Can't register '{0}' as service. sc.exe exit code: {1}, sc.exe completed for less than 5 seconds: {2}", fullBootstrapExecutableFilePath, proc.ExitCode, exitedNormally);
        }
        return result;
    }

    private static ExecutionResult ConfigureBootstrapServiceRestartsOnFailure() {
        ExecutionResult result = new();
        ProcessStartInfo psi = new() {
            FileName = "sc.exe",
            Arguments = string.Format("failure \"{0}\" reset= 600 actions= restart/0/restart/0/restart/0", _ccs3ClientAppBootstrapWindowsServiceName)
        };
        Console.WriteLine("Configuring '{0}' to restart after failure", _ccs3ClientAppBootstrapWindowsServiceName);
        Console.WriteLine("sc.exe {0}", psi.Arguments);
        using Process proc = Process.Start(psi)!;
        bool exitedNormally = proc.WaitForExit(TimeSpan.FromSeconds(5));
        if (exitedNormally && proc.ExitCode == 0) {
            result.Success = true;
        } else {
            result.Success = false;
            result.ErrorMessage = string.Format("Can't register '{0}' as service. sc.exe exit code: {1}, sc.exe completed for less than 5 seconds: {2}", _ccs3ClientAppBootstrapWindowsServiceName, proc.ExitCode, exitedNormally);
        }
        return result;
    }


    private static void ShowNotPrivilegedNotice() {
        Console.WriteLine("-----");
        Console.WriteLine("The process is not privileged. Operations could fail.");
        Console.WriteLine("Start this application as administrator.");
        Console.WriteLine("-----");
        Console.WriteLine();
    }

    private static CommandLineParams ParseCommandLine(string[] args) {
        CommandLineParams cmdParams = new();
        List<string> unknownParams = new();
        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--contentFilePath":
                    cmdParams.ContentFilePath = args[i + 1];
                    i++;
                    break;
                case "--static-files-service-base-url":
                    cmdParams.StaticFilesServiceBaseUrl = args[i + 1];
                    i++;
                    break;
                case "--pc-connector-service-base-url":
                    cmdParams.PcConnectorServiceBaseUrl = args[i + 1];
                    i++;
                    break;
                case "--client-app-windows-service-local-base-url":
                    cmdParams.ClientAppWindowsServiceLocalBaseUrl = args[i + 1];
                    i++;
                    break;
                case "--certificate-authority-issuer-certificate-thumbprint":
                    cmdParams.CertificateAuthorityIssuerCertificateThumbprint = args[i + 1];
                    i++;
                    break;
                case "--pc-connector-service-certificate-thumbprint":
                    cmdParams.PcConnectorServiceCertificateThumbprint = args[i + 1];
                    i++;
                    break;
                case "--install-folder":
                    cmdParams.InstallFolder = args[i + 1];
                    i++;
                    break;
                case "--skip-services":
                    cmdParams.SkipServices = true;
                    break;
                case "--uninstall":
                    cmdParams.Uninstall = true;
                    break;
                default:
                    unknownParams.Add(args[i]);
                    break;
            }
        }
        if (unknownParams.Count > 0) {
            cmdParams.UnknownParameters = unknownParams.ToArray();
        }
        return cmdParams;
    }

    private static void SetDefaultCommandLineParamValues(CommandLineParams cmdParams) {
        if (string.IsNullOrEmpty(cmdParams.ContentFilePath)) {
            cmdParams.ContentFilePath = "Ccs3ClientAppBootstrapWindowsService.zip";
        }
    }

    private static void ShowUsage() {
        Console.WriteLine();
        Console.WriteLine("----------------------------------------------------");
        Console.WriteLine();
        Console.WriteLine("A file named Ccs3ClientAppBootstrapWindowsService.zip containing the bootstrap service files must exist in current folder or must be available on the static files service.");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine();
        Console.WriteLine("Ccs3ClientAppBootstrapWindowsServiceInstaller.exe [--static-files-service-base-url https://<name-or-ip-address>:<port>] [--pc-connector-service-base-url https://<name-or-ip-address>:<port>] [--client-app-windows-service-local-base-url https://localhost:<port> [--certificate-authority-issuer-certificate-thumbprint <thumbprint>] [--pc-connector-service-certificate-thumbprint <thumbprint>]");
        Console.WriteLine();
        Console.WriteLine("- Optional parameter --static-files-service-base-url specifies the URL where the static files are served. It is used by the bootstrap service to download other client application files. The provided value must also contain the port and will be created as system environment variable named {0}", Ccs3EnvironmentVariableNames.CCS3_STATIC_FILES_SERVICE_BASE_URL);
        Console.WriteLine("- Optional parameter --pc-connector-service-base-url specifies the URL of the PC-Connector. It is used by the client application service to connect the computer to the CCS3 system. The provided value will be created as system environment variable named {0}", Ccs3EnvironmentVariableNames.CCS3_PC_CONNECTOR_SERVICE_BASE_URL);
        Console.WriteLine("- Optional parameter --client-app-windows-service-local-base-url specifies the URL on which the client app service will listen for connections from the client app. This should point to https://localhost:30000. It is used by the client application to connect to the client application Windows service. The provided value will be created as system environment variable named {0}. A trusted certificate with the provided host name or IP address as CN must exist in the certificate storage to avoid certificate errors in the client browser that shows session information to the customer. It is recommended to use either https://localhost:<port> or https://127.0.0.1:<port> to avoid exposing client app Windows service to other machines in the network", Ccs3EnvironmentVariableNames.CCS3_CLIENT_APP_WINDOWS_SERVICE_LOCAL_BASE_URL);
        Console.WriteLine("- Optional parameter --certificate-authority-issuer-certificate-thumbprint specifies the thumbprint of the CA certificate that issued other certificates. You can see the thumbprint by opening Certificate Manager - Local Computer - Truster Root Certificate Authorities - find the CCS3 Certificate Authority certificate - double-click - go to Details and click on Thumbprint. The provided value will be created as system environment variable named {0}", Ccs3EnvironmentVariableNames.CCS3_CERTIFICATE_AUTHORITY_ISSUER_CERTIFICATE_THUMBPRINT);
        Console.WriteLine("- Optional parameter --pc-connector-service-certificate-thumbprint specifies the thumbprint of the PC Connector service certificate");
        Console.WriteLine("- Optional parameter --skip-services specifies that Windows services registration must be skipped");
        Console.WriteLine("- Optional parameter --uninstall will unregister CCS3 services and will remove environment variables. It will not delete the files - they must be deleted manually");

        Console.WriteLine();
        Console.WriteLine("Samples:");
        Console.WriteLine("- Installs only the CCS3 Client App Bootstrap Windows Service - use it only if you already have all the environment variables set or if they will be set manually:");
        Console.WriteLine("Ccs3ClientAppBootstrapWindowsServiceInstaller.exe");
        Console.WriteLine();
        Console.WriteLine("- Installs the CCS3 Client App Bootstrap Windows Service and also sets the environment variables using IP addresses:");
        Console.WriteLine("Ccs3ClientAppBootstrapWindowsServiceInstaller.exe --static-files-service-base-url https://192.168.6.9:65500 --pc-connector-service-base-url wss://192.168.6.9:65501 --client-app-windows-service-local-base-url https://localhost:30000 --certificate-authority-issuer-certificate-thumbprint 79e03156810b9e15faf79e16497e25e39a7e7095 --pc-connector-service-certificate-thumbprint F5848FD93B1CC629CF56FEBAB21DBD4A03C73ECF");
        Console.WriteLine();
        Console.WriteLine("- Installs the CCS3 Client App Bootstrap Windows Service and also sets the environment variables using host names:");
        Console.WriteLine("Ccs3ClientAppBootstrapWindowsServiceInstaller.exe --static-files-service-base-url https://ccs3-server-pc:65500 --pc-connector-service-base-url wss://ccs3-server-pc:65501 --client-app-windows-service-local-base-url https://localhost:30000 --certificate-authority-issuer-certificate-thumbprint 79e03156810b9e15faf79e16497e25e39a7e7095 --pc-connector-service-certificate-thumbprint F5848FD93B1CC629CF56FEBAB21DBD4A03C73ECF");
        Console.WriteLine();
        Console.WriteLine("- Uninstalls without deleting the files and directories:");
        Console.WriteLine("Ccs3ClientAppBootstrapWindowsServiceInstaller.exe --uninstall");

        Console.WriteLine("----------------------------------------------------");
        Console.WriteLine();
    }

    private class CommandLineParams {
        public string ContentFilePath { get; set; }
        public string? StaticFilesServiceBaseUrl { get; set; }
        public string? PcConnectorServiceBaseUrl { get; set; }
        public string? ClientAppWindowsServiceLocalBaseUrl { get; set; }
        public string? CertificateAuthorityIssuerCertificateThumbprint { get; set; }
        public string? PcConnectorServiceCertificateThumbprint { get; set; }
        public string? InstallFolder { get; set; }
        public string[] UnknownParameters { get; set; }
        public bool SkipServices { get; set; }
        public bool Uninstall { get; set; }
    }

    private static class Ccs3EnvironmentVariableNames {
        public static readonly string CCS3_STATIC_FILES_SERVICE_BASE_URL = "CCS3_STATIC_FILES_SERVICE_BASE_URL";
        public static readonly string CCS3_PC_CONNECTOR_SERVICE_BASE_URL = "CCS3_PC_CONNECTOR_SERVICE_BASE_URL";
        public static readonly string CCS3_CLIENT_APP_WINDOWS_SERVICE_LOCAL_BASE_URL = "CCS3_CLIENT_APP_WINDOWS_SERVICE_LOCAL_BASE_URL";
        public static readonly string CCS3_CERTIFICATE_AUTHORITY_ISSUER_CERTIFICATE_THUMBPRINT = "CCS3_CERTIFICATE_AUTHORITY_ISSUER_CERTIFICATE_THUMBPRINT";
        public static readonly string CCS3_PC_CONNECTOR_SERVICE_CERTIFICATE_THUMBPRINT = "CCS3_PC_CONNECTOR_SERVICE_CERTIFICATE_THUMBPRINT";

    }

    private enum ExitCode {
        Success = 0,
        UnknownParameterFound = 1,
    }

    private class ExecutionResult {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public string? ErrorMessage { get; set; }
    }

    private class ExecutionResultWithName {
        public string Name { get; set; }
        public ExecutionResult ExecutionResult { get; set; }
    }
}
