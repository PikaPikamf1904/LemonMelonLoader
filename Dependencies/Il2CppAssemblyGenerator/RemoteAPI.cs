using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;
using Semver;

#pragma warning disable 0649

namespace MelonLoader.Il2CppAssemblyGenerator
{
    internal static class RemoteAPI
    {
        internal class InfoStruct
        {
            internal string ForceDumperVersion = null;
            internal string ObfuscationRegex = null;
            internal string MappingURL = null;
            internal string MappingFileSHA512 = null;
        }
        internal static InfoStruct Info = new InfoStruct();

        /// <summary>A host answered, also when it only said that it does not know the game.</summary>
        internal static bool Answered;

        private class HostInfo
        {
            internal string URL = null;
            internal LemonFunc<string, InfoStruct> Func = null;
            internal HostInfo(string url, LemonFunc<string, InfoStruct> func)
            {
                URL = url;
                Func = func;
            }
        }
        private static List<HostInfo> HostList = null;

        static RemoteAPI()
        {
            string gamename = Regex.Replace(InternalUtils.UnityInformationHandler.GameName, "[^a-zA-Z0-9_.]+", "-", RegexOptions.Compiled).ToLowerInvariant();

            HostList = new List<HostInfo> {
                new HostInfo($"{DefaultHostInfo.Melon.API_URL}{gamename}", DefaultHostInfo.Melon.Contact),
                new HostInfo($"{DefaultHostInfo.Melon.API_URL_1}{gamename}", DefaultHostInfo.Melon.Contact),
                new HostInfo($"{DefaultHostInfo.Melon.API_URL_2}{gamename}", DefaultHostInfo.Melon.Contact),
                new HostInfo($"{DefaultHostInfo.Melon.API_URL_SAMBOY}{gamename}", DefaultHostInfo.Melon.Contact),
                new HostInfo($"{DefaultHostInfo.Melon.API_URL_DUBYADUDE}{gamename}", DefaultHostInfo.Melon.Contact),
            };
        }

        internal static void Contact()
        {
            Core.Logger.Msg("Contacting RemoteAPI...");

            ContactHosts();

            Core.Logger.Msg($"RemoteAPI.DumperVersion = {(string.IsNullOrEmpty(Info.ForceDumperVersion) ? "null" : Info.ForceDumperVersion)}");
            Core.Logger.Msg($"RemoteAPI.ObfuscationRegex = {(string.IsNullOrEmpty(Info.ObfuscationRegex) ? "null" : Info.ObfuscationRegex)}");
            Core.Logger.Msg($"RemoteAPI.MappingURL = {(string.IsNullOrEmpty(Info.MappingURL) ? "null" : Info.MappingURL)}");
            Core.Logger.Msg($"RemoteAPI.MappingFileSHA512 = {(string.IsNullOrEmpty(Info.MappingFileSHA512) ? "null" : Info.MappingFileSHA512)}");
        }

        private static readonly TimeSpan ContactTimeLimit = TimeSpan.FromSeconds(15);

        // Connecting has its own limit; this one ends a server that accepts the connection and then stays silent.
        private static readonly TimeSpan AnswerTimeLimit = TimeSpan.FromSeconds(12);

        private static void ContactHosts()
        {
            if ((HostList == null) || (HostList.Count <= 0))
                return;

            // This runs on Unity's thread on every launch, so the game shows nothing until it returns. The answer is
            // optional (404 is the usual one); without a usable network, stop after about two host timeouts.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            foreach (HostInfo info in HostList)
            {
                if (string.IsNullOrEmpty(info.URL) || (info.Func == null))
                    continue;

                if (elapsed.Elapsed > ContactTimeLimit)
                {
                    Core.Logger.Warning($"No RemoteAPI host answered within {ContactTimeLimit.TotalSeconds:F0} s; continuing without it.");
                    break;
                }

                MelonDebug.Msg($"ContactURL = {info.URL}");

                string Response = null;
                try
                {
                    using var limit = new System.Threading.CancellationTokenSource(AnswerTimeLimit);
                    var result = Core.webClient.GetAsync(info.URL, limit.Token).Result;
                    result.EnsureSuccessStatusCode();
                    Response = result.Content.ReadAsStringAsync().Result;
                }
                catch (Exception ex)
                {
                    if (ex is not HttpRequestException {StatusCode: {}} hre)
                    {
                        Core.Logger.Warning($"RemoteAPI Host is not reachable ({info.URL}): {ex.GetBaseException().Message}");
                        MelonDebug.Msg(ex.ToString());
                        continue;
                    }

                    if (hre.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        Core.Logger.Msg($"Game Not Found on RemoteAPI Host ({info.URL})");
                        Answered = true;
                        break;
                    }

                    Core.Logger.Error($"WebException ({hre.StatusCode}) while Contacting RemoteAPI Host ({info.URL}): {ex}");
                    continue;
                }

                Answered = true;
                var isResponseNull = string.IsNullOrEmpty(Response);
                MelonDebug.Msg($"Response = {(isResponseNull ? "null" : Response) }");
                if (isResponseNull)
                    break;

                InfoStruct returnInfo = info.Func(Response);
                if (returnInfo == null)
                    continue;

                if (returnInfo.ForceDumperVersion != null && SemVersion.Parse(returnInfo.ForceDumperVersion) <= SemVersion.Parse("2022.0.2"))
                    returnInfo.ForceDumperVersion = null;

                Info = returnInfo;
                break;
            }
        }

        private class DefaultHostInfo
        {
            internal static class Melon
            {
                internal static string API_VERSION = "v1";
                internal static string API_URL = $"https://api.melonloader.com/api/{API_VERSION}/game/";
                internal static string API_URL_1 = $"https://api-1.melonloader.com/api/{API_VERSION}/game/";
                internal static string API_URL_2 = $"https://api-2.melonloader.com/api/{API_VERSION}/game/";
                internal static string API_URL_SAMBOY = $"https://melon.samboy.dev/api/{API_VERSION}/game/";
                internal static string API_URL_DUBYADUDE = $"https://melon.dubyadu.de/api/{API_VERSION}/game/";

                internal static InfoStruct Contact(string response_str)
                {
                    ResponseStruct responseobj = MelonUtils.ParseJSONStringtoStruct<ResponseStruct>(response_str);
                    if (responseobj == null)
                        return null;

                    InfoStruct returninfo = new InfoStruct();
                    returninfo.ForceDumperVersion = responseobj.forceCpp2IlVersion;
                    returninfo.ObfuscationRegex = responseobj.obfuscationRegex;
                    returninfo.MappingURL = responseobj.mappingUrl;
                    returninfo.MappingFileSHA512 = responseobj.mappingFileSHA512;
                    return returninfo;
                }

                internal class ResponseStruct
                {
                    public string gameSlug = null;
                    public string gameName = null;
                    public string mappingUrl = null;
                    public string mappingFileSHA512 = null;
                    public string forceCpp2IlVersion = null;
                    public string forceUnhollowerVersion = null; //TODO: Remove this from the API
                    public string obfuscationRegex = null;
                }
            }
        }
    }
}
