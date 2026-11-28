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
        private const string DeviceKeyJsonPath = "data/device_key.json";

        private static DeviceKeyPair? cachedKeyPair;

        /// <summary>Par de claves asimétricas ECDSA NIST P-256 de este dispositivo.</summary>
        public static DeviceKeyPair? DeviceKey => cachedKeyPair;

        /// <summary>Huella digital pública del dispositivo actual (SHA-256 de la clave pública SPKI).</summary>
        public static string DeviceFingerprint => cachedKeyPair?.GetFingerprint() ?? string.Empty;

        /// <summary>
        /// Inicializa o recupera el par de claves asimétricas del dispositivo.
        /// </summary>
        public static string Initialize(IModHelper helper)
        {
            InitializeDeviceKey(helper);
            return DeviceFingerprint;
        }

        /// <summary>
        /// Inicializa o carga la clave privada del dispositivo. Si no existe, genera una nueva clave NIST P-256
        /// con persistencia atómica y permisos restringidos (0600 en Linux).
        /// </summary>
        public static DeviceKeyPair InitializeDeviceKey(IModHelper helper)
        {
            if (cachedKeyPair != null)
                return cachedKeyPair;

            string fullPath = Path.Combine(helper.DirectoryPath, DeviceKeyJsonPath);

            try
            {
                cachedKeyPair = DeviceKeyStorage.LoadOrGenerate(fullPath, out bool isNew);
                if (isNew)
                {
                    try
                    {
                        string pkcs8Base64 = Convert.ToBase64String(cachedKeyPair.ExportPkcs8PrivateKey());
                        helper.Data.WriteGlobalData(GlobalDataDeviceKey, pkcs8Base64);
                    }
                    catch
                    {
                        // Respaldo secundario
                    }
                }
                return cachedKeyPair;
            }
            catch (Exception ex)
            {
                // Si la carga falló por corrupción, intentar recuperar desde GlobalData si está disponible
                string? globalDataKey = helper.Data.ReadGlobalData<string>(GlobalDataDeviceKey);
                if (!string.IsNullOrWhiteSpace(globalDataKey))
                {
                    try
                    {
                        byte[] bytes = Convert.FromBase64String(globalDataKey.Trim());
                        cachedKeyPair = DeviceKeyPair.FromPkcs8PrivateKey(bytes);
                        DeviceKeyStorage.SaveAtomic(fullPath, cachedKeyPair);
                        return cachedKeyPair;
                    }
                    catch
                    {
                        // Clave en GlobalData también corrupta
                    }
                }

                // Fallo cerrado seguro: relanzar para que no se conceda acceso silencioso con claves falsas
                throw new InvalidOperationException($"No se pudo inicializar la clave del dispositivo: {ex.Message}", ex);
            }
        }
    }
}
