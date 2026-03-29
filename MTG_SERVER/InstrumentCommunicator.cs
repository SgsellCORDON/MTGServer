using System;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using NationalInstruments.Visa;
using NationalInstruments.DAQmx;

using Ivi.Visa;

public enum ConnectionType
{
    RS232,
    GPIB,
    USB
}

public class InstrumentCommunicator : IDisposable
{
    private readonly string address;
    private readonly ConnectionType connectionType;
    private SerialPort? serialPort;
    private IVisaSession? visaSession;
    //private IMessage? messageSession;
    private MessageBasedSession? messageSession;
    private ResourceManager? resourceManager;
    private bool isConnected;

    public InstrumentCommunicator(string address, ConnectionType connectionType)
    {
        this.address = address ?? throw new ArgumentNullException(nameof(address));
        this.connectionType = connectionType;
        isConnected = false;
    }

    public void Connect()
    {
        if (isConnected)
            return;

        try
        {
            Console.WriteLine($"Tentative de connexion à {address} ({connectionType})");
            switch (connectionType)
            {
                case ConnectionType.RS232:
                    serialPort = new SerialPort(address, 9600, Parity.None, 8, StopBits.One)
                    {
                        DtrEnable = true,
                        ReadTimeout = 5000,
                        WriteTimeout = 5000
                    };
                    serialPort.Open();
                    Console.WriteLine($"Connexion RS232 réussie à {address}");
                    break;

                case ConnectionType.GPIB:
                case ConnectionType.USB:
                    resourceManager = new ResourceManager();
                    visaSession = (IVisaSession)resourceManager.Open(address);
                    messageSession = (MessageBasedSession)visaSession;
                    Console.WriteLine($"Connexion VISA réussie à {address}");
                    break;

                default:
                    throw new NotSupportedException("Type de connexion non supporté.");
            }
            isConnected = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Échec de connexion à {address} : {ex.Message}");
            throw new Exception($"Erreur lors de la connexion à {address} : {ex.Message}\n{ex.StackTrace}");
        }
    }

    public string SendCommand(string command)
    {
        if (!isConnected)
            throw new InvalidOperationException("Non connecté à l'équipement.");

        try
        {
            switch (connectionType)
            {
                case ConnectionType.RS232:
                    serialPort!.Write(command + "\n");
                    Thread.Sleep(100);
                    if (command.EndsWith("?"))
                    {
                        return serialPort.ReadExisting().Trim();
                    }
                    return "Commande exécutée";

                case ConnectionType.GPIB:
                case ConnectionType.USB:
                    messageSession!.RawIO.Write(command + "\n");
                    Thread.Sleep(100);
                    if (command.EndsWith("?"))
                    {
                       
                        return messageSession!.RawIO.ReadString(100).Trim();

                    }
                    return "Commande exécutée";

                default:
                    throw new NotSupportedException("Type de connexion non supporté.");
            }
        }
        catch (Exception ex)
        {
            throw new Exception($"Erreur lors de l'envoi de la commande '{command}' : {ex.Message}");
        }
    }

    public void Disconnect()
    {
        if (!isConnected)
            return;

        try
        {
            switch (connectionType)
            {
                case ConnectionType.RS232:
                    serialPort?.Close();
                    serialPort?.Dispose();
                    serialPort = null;
                    break;

                case ConnectionType.GPIB:
                case ConnectionType.USB:
                    if (messageSession != null)
                    {
                        Marshal.ReleaseComObject(messageSession);
                        messageSession = null;
                    }
                    if (visaSession != null)
                    {
                        Marshal.ReleaseComObject(visaSession);
                        visaSession = null;
                    }
                    if (resourceManager != null)
                    {
                        Marshal.ReleaseComObject(resourceManager);
                        resourceManager = null;
                    }
                    break;
            }
            isConnected = false;
        }
        catch (Exception ex)
        {
            throw new Exception($"Erreur lors de la déconnexion : {ex.Message}");
        }
    }

    public void Dispose()
    {
        Disconnect();
    }
}