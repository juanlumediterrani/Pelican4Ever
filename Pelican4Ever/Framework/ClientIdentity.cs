using System;
using System.IO;
using Pelican4Ever.Core.Security;
using StardewModdingAPI;

namespace Pelican4Ever.Framework
{
    /// <summary>
    /// Gestiona la identidad persistente de este cliente/máquina mediante un par de claves asimétricas ECDSA P-256 (Protocolo P4E\x02).
    /// </summary>
    public static class ClientIdentity
    {
        private const string GlobalDataDeviceKey = "pelican4ever-device-key";
        private const string GlobalDataDeviceKeyPrev = "pelican4ever-device-key-prev";
        private const string DeviceKeyJsonPath = "data/device_key.json";

        private static DeviceKeyPair? cachedKeyPair;

        /// <summary>Par de claves asimétricas ECDSA NIST P-256 de este dispositivo.</summary>
        public static DeviceKeyPair? DeviceKey => cachedKeyPair;

        /// <summary>Huella digital pública del dispositivo actual (SHA-256 de la clave pública SPKI).</summary>
        public static string DeviceFingerprint => cachedKeyPair?.GetFingerprint() ?? string.Empty;

        /// <summary>
        /// Inicializa o recupera el par de claves asimétricas del dispositivo.
        /// </summary>
        public static string Initialize(IModHelper helper, IMonitor? monitor = null)
        {
            InitializeDeviceKey(helper, monitor);
            return DeviceFingerprint;
        }

        /// <summary>
        /// Inicializa o carga la clave privada del dispositivo. Si falta <c>data/device_key.json</c> (p. ej. tras actualizar el mod),
        /// restaura primero desde GlobalData (<c>pelican4ever-device-key</c>) antes de generar una clave nueva.
        /// </summary>
        public static DeviceKeyPair InitializeDeviceKey(IModHelper helper, IMonitor? monitor = null)
        {
            if (cachedKeyPair != null)
                return cachedKeyPair;

            string fullPath = Path.Combine(helper.DirectoryPath, DeviceKeyJsonPath);
            string? existingGlobalKey = TryReadGlobalDataString(helper, GlobalDataDeviceKey);

            // 1. Si falta el fichero local (o su .tmp) pero hay respaldo válido en GlobalData, restaurarlo antes de generar uno nuevo
            if (!File.Exists(fullPath) && !File.Exists(fullPath + ".tmp") && !string.IsNullOrWhiteSpace(existingGlobalKey))
            {
                if (TryLoadFromPkcs8Base64(existingGlobalKey, out DeviceKeyPair? restored) && restored != null)
                {
                    DeviceKeyStorage.SaveAtomic(fullPath, restored);
                    cachedKeyPair = restored;
                    monitor?.Log($"[ClientIdentity] Clave del dispositivo restaurada desde respaldo GlobalData (huella: {restored.GetFingerprint()[..12]}...).", LogLevel.Info);
                    return restored;
                }
            }

            try
            {
                cachedKeyPair = DeviceKeyStorage.LoadOrGenerate(fullPath, out bool isNew);
                string pkcs8Base64 = Convert.ToBase64String(cachedKeyPair.ExportPkcs8PrivateKey());

                if (isNew)
                {
                    if (!string.IsNullOrWhiteSpace(existingGlobalKey) && !string.Equals(existingGlobalKey.Trim(), pkcs8Base64, StringComparison.Ordinal))
                    {
                        TryWriteGlobalDataString(helper, GlobalDataDeviceKeyPrev, existingGlobalKey.Trim());
                        monitor?.Log($"[ClientIdentity] Se generó una nueva clave de dispositivo ({cachedKeyPair.GetFingerprint()[..12]}...) existiendo una previa en GlobalData; la anterior se conservó en '{GlobalDataDeviceKeyPrev}'.", LogLevel.Warn);
                    }
                    TryWriteGlobalDataString(helper, GlobalDataDeviceKey, pkcs8Base64);
                }
                else if (string.IsNullOrWhiteSpace(existingGlobalKey) || !string.Equals(existingGlobalKey.Trim(), pkcs8Base64, StringComparison.Ordinal))
                {
                    if (!string.IsNullOrWhiteSpace(existingGlobalKey))
                        TryWriteGlobalDataString(helper, GlobalDataDeviceKeyPrev, existingGlobalKey.Trim());
                    TryWriteGlobalDataString(helper, GlobalDataDeviceKey, pkcs8Base64);
                }

                return cachedKeyPair;
            }
            catch (Exception ex)
            {
                // Si la carga falló por corrupción, intentar recuperar desde GlobalData si está disponible
                if (!string.IsNullOrWhiteSpace(existingGlobalKey) && TryLoadFromPkcs8Base64(existingGlobalKey, out DeviceKeyPair? recovered))
                {
                    cachedKeyPair = recovered!;
                    DeviceKeyStorage.SaveAtomic(fullPath, cachedKeyPair);
                    monitor?.Log($"[ClientIdentity] Clave local corrupta; restaurada desde GlobalData (huella: {cachedKeyPair.GetFingerprint()[..12]}...).", LogLevel.Warn);
                    return cachedKeyPair;
                }

                // Fallo cerrado seguro: relanzar para que no se conceda acceso silencioso con claves falsas
                throw new InvalidOperationException($"No se pudo inicializar la clave del dispositivo: {ex.Message}", ex);
            }
        }

        private static bool TryLoadFromPkcs8Base64(string base64, out DeviceKeyPair? keyPair)
        {
            keyPair = null;
            try
            {
                byte[] bytes = Convert.FromBase64String(base64.Trim());
                keyPair = DeviceKeyPair.FromPkcs8PrivateKey(bytes);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string? TryReadGlobalDataString(IModHelper helper, string key)
        {
            try { return helper.Data.ReadGlobalData<string>(key); }
            catch { return null; }
        }

        private static void TryWriteGlobalDataString(IModHelper helper, string key, string value)
        {
            try { helper.Data.WriteGlobalData(key, value); }
            catch { }
        }
    }
}
