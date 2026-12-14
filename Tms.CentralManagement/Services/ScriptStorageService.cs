using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;

namespace Tms.CentralManagement.Services
{
    /// <summary>
    /// Handles streaming SQL script identifier extraction and static file storage on disk
    /// so multi-megabyte SQL scripts are never held in memory or serialized into polling JSON.
    /// </summary>
    public static class ScriptStorageService
    {
        private static readonly Regex BlockHeaderRegex = new(
            @"^\s*-{2,}\s*(?:NEW\s+SCRIPT\s+|SCRIPT\s+)?\[?([a-zA-Z0-9][a-zA-Z0-9\._\-]*)\]?\s*(?:-{2,})?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex GoKeywordRegex = new(
            @"\bGO\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AlphaNumRegex = new(
            @"[a-zA-Z0-9]",
            RegexOptions.Compiled);

        /// <summary>
        /// Extracts the last non-empty bulk script block identifier from <paramref name="scriptContent"/>
        /// without materializing all blocks in memory, falling back to the script filename without extension.
        /// </summary>
        public static string ExtractLastScriptIdentifier(string scriptName, string? scriptContent)
        {
            var fallback = Path.GetFileNameWithoutExtension(scriptName ?? string.Empty);
            if (string.IsNullOrWhiteSpace(scriptContent))
            {
                return fallback;
            }

            using var reader = new StringReader(scriptContent);
            string? line;
            string? currentBlockNumber = null;
            string? lastValidBlockNumber = null;
            var currentContent = new StringBuilder();

            while ((line = reader.ReadLine()) != null)
            {
                var match = BlockHeaderRegex.Match(line);
                bool isValidBlockMatch = false;
                string blockNumber = string.Empty;

                if (match.Success)
                {
                    blockNumber = match.Groups[1].Value.Trim();
                    bool startsWithDigit = blockNumber.Length > 0 && char.IsDigit(blockNumber[0]);
                    bool hasNewScript = line.Contains("NEW SCRIPT", StringComparison.OrdinalIgnoreCase) ||
                                        line.Contains("SCRIPT ", StringComparison.OrdinalIgnoreCase);

                    if (startsWithDigit || hasNewScript)
                    {
                        isValidBlockMatch = true;
                    }
                }

                if (isValidBlockMatch)
                {
                    if (currentBlockNumber != null && HasSqlStatements(currentContent.ToString()))
                    {
                        lastValidBlockNumber = currentBlockNumber;
                    }

                    currentContent.Clear();
                    currentBlockNumber = blockNumber;
                }
                else if (currentBlockNumber != null)
                {
                    currentContent.AppendLine(line);
                }
            }

            if (currentBlockNumber != null && HasSqlStatements(currentContent.ToString()))
            {
                lastValidBlockNumber = currentBlockNumber;
            }

            return !string.IsNullOrEmpty(lastValidBlockNumber) ? lastValidBlockNumber : fallback;
        }

        /// <summary>
        /// Resolves the physical directory where static SQL script files are stored under /packages/scripts.
        /// </summary>
        public static string GetScriptsDirectory(IWebHostEnvironment? env)
        {
            var webRoot = env?.WebRootPath;
            if (string.IsNullOrWhiteSpace(webRoot))
            {
                var contentRoot = env?.ContentRootPath;
                if (string.IsNullOrWhiteSpace(contentRoot))
                {
                    contentRoot = Directory.GetCurrentDirectory();
                }
                webRoot = Path.Combine(contentRoot, "wwwroot");
            }

            return Path.Combine(webRoot, "packages", "scripts");
        }

        /// <summary>
        /// Builds the relative URL and physical file path for a script ID + filename.
        /// </summary>
        public static (string fileName, string relativeUrl) BuildScriptFileLocation(int scriptId, string scriptName)
        {
            var rawName = Path.GetFileName(string.IsNullOrWhiteSpace(scriptName) ? "script.sql" : scriptName.Trim());
            var invalidChars = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(rawName.Length);
            foreach (char c in rawName)
            {
                sb.Append(Array.IndexOf(invalidChars, c) >= 0 || c == ' ' ? '_' : c);
            }

            var safeName = sb.ToString();
            if (string.IsNullOrWhiteSpace(safeName))
            {
                safeName = "script.sql";
            }

            var fileName = $"script_{scriptId}_{safeName}";
            return (fileName, $"/packages/scripts/{fileName}");
        }

        /// <summary>
        /// Ensures the script file exists on disk under wwwroot/packages/scripts and returns its relative URL.
        /// </summary>
        public static string EnsureScriptFileOnDisk(
            int scriptId,
            string scriptName,
            string scriptContent,
            IWebHostEnvironment? env,
            bool overwrite = false)
        {
            var scriptsDir = GetScriptsDirectory(env);
            Directory.CreateDirectory(scriptsDir);

            var (fileName, relativeUrl) = BuildScriptFileLocation(scriptId, scriptName);
            var fullPath = Path.Combine(scriptsDir, fileName);

            if (overwrite || !File.Exists(fullPath))
            {
                var tempPath = Path.Combine(scriptsDir, $".tmp_{Guid.NewGuid():N}_{fileName}");
                File.WriteAllText(tempPath, scriptContent ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, fullPath, overwrite: true);
            }

            return relativeUrl;
        }

        /// <summary>
        /// Resolves a physical path safely within the scripts directory if the file exists on disk.
        /// </summary>
        public static string? TryGetExistingPhysicalPath(int scriptId, string scriptName, IWebHostEnvironment? env)
        {
            var scriptsDir = Path.GetFullPath(GetScriptsDirectory(env));
            var (fileName, _) = BuildScriptFileLocation(scriptId, scriptName);
            var fullPath = Path.GetFullPath(Path.Combine(scriptsDir, fileName));

            if (!fullPath.StartsWith(scriptsDir, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return File.Exists(fullPath) ? fullPath : null;
        }

        private static bool HasSqlStatements(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return false;
            }

            string stripped = StripSqlComments(content);
            stripped = GoKeywordRegex.Replace(stripped, "");
            stripped = stripped.Replace(";", "").Trim();
            return AlphaNumRegex.IsMatch(stripped);
        }

        private static string StripSqlComments(string sql)
        {
            if (string.IsNullOrEmpty(sql))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(sql.Length);
            bool inSingleLineComment = false;
            bool inMultiLineComment = false;
            bool inString = false;

            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                char next = i + 1 < sql.Length ? sql[i + 1] : '\0';

                if (inSingleLineComment)
                {
                    if (c == '\r' || c == '\n')
                    {
                        inSingleLineComment = false;
                        sb.Append(c);
                    }
                    continue;
                }

                if (inMultiLineComment)
                {
                    if (c == '*' && next == '/')
                    {
                        inMultiLineComment = false;
                        i++;
                    }
                    continue;
                }

                if (inString)
                {
                    sb.Append(c);
                    if (c == '\'')
                    {
                        if (next == '\'')
                        {
                            sb.Append(next);
                            i++;
                        }
                        else
                        {
                            inString = false;
                        }
                    }
                    continue;
                }

                if (c == '-' && next == '-')
                {
                    inSingleLineComment = true;
                    i++;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    inMultiLineComment = true;
                    i++;
                    continue;
                }
                if (c == '\'')
                {
                    inString = true;
                    sb.Append(c);
                    continue;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }
    }
}
