using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

public class MultiClientServer
{
    private TcpListener listener;
    private bool isRunning;
    private const string sendKeyword = "_sendSize_";
    private const string receivedKeyword = "_receivedSize_";
    private List<ClientInfo> clients;
    private int clientIdCounter = 0;
    private static readonly string logFilePath = Path.Combine(Environment.CurrentDirectory, "server_log.txt");
    private Dictionary<string, string>? mtgTokens;
    private Dictionary<string, Dictionary<string, string>>? equipmentCommands;
    private List<Dictionary<string, string>>? testbenchConfig;//InstrumentCommunicator
    private Dictionary<string, InstrumentCommunicator> instruments;
    private Process? ftdiProcess; // Pour gérer le processus FTDI


    public MultiClientServer()
    {
        listener = new TcpListener(IPAddress.Any, 49900);
        isRunning = true;
        clients = new List<ClientInfo>();
        //instruments = new Dictionary<string, InstrumentCommunicator>();
        LoadJsonFiles();
    }

     private void LoadJsonFiles()
    {
        try
        {
            mtgTokens = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText("tokens_MTG.json"))
                ?? throw new InvalidOperationException("tokens_MTG.json est vide ou invalide.");
            equipmentCommands = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText("equipements.json"))
                ?? throw new InvalidOperationException("equipements.json est vide ou invalide.");
            var config = JsonSerializer.Deserialize<Dictionary<string, List<Dictionary<string, string>>>>(File.ReadAllText("banc.json"))
                ?? throw new InvalidOperationException("banc.json est vide ou invalide.");
            testbenchConfig = config["equipements"] ?? throw new InvalidOperationException("Aucun équipement trouvé dans banc.json.");
        }
        catch (Exception ex)
        {
            Log($"Erreur lors du chargement des fichiers JSON : {ex.Message}");
            throw;
        }
    }

    private string InitializeInstruments()
{
    if (testbenchConfig == null)
    {
        Log("testbenchConfig est null, rien à initialiser.");
        return "Erreur : configuration des équipements non chargée.";
    }

    foreach (var instrument in instruments.Values)
    {
        instrument.Disconnect();
    }
    instruments.Clear();

    List<string> failedDevices = new List<string>();

    foreach (var device in testbenchConfig)
    {
        ConnectionType connType;
        if (device["address"].StartsWith("GPIB"))
            connType = ConnectionType.GPIB;
        else if (device["address"].StartsWith("USB"))
            connType = ConnectionType.USB; 
        else
            connType = ConnectionType.RS232; 

        var communicator = new InstrumentCommunicator(device["address"], connType);
        try
        {
            communicator.Connect();
            instruments[device["name"]] = communicator;
            Log($"Instrument {device["name"]} connecté à {device["address"]}");
        }
        catch (Exception ex)
        {
            Log($"Erreur de connexion à {device["name"]} : {ex.Message}");
            failedDevices.Add($"{device["name"]} ({device["address"]})");
        }
    }

    if (failedDevices.Count == 0)
    {
        return "OK";
    }
    else
    {
        return "Équipements non initialisés :\r\n" + string.Join("\r\n", failedDevices);
    }
}


    public void Start()
    {
        // Lancer le driver FTDI 
        // (si le FTDI n'est pas present retour :erreur : Échec configuration fréquence : FT_OTHER_ERROR )
       /* try
        {
            string ftdiExePath = Path.Combine(Environment.CurrentDirectory, "FTDI_driver_c.exe");
            if (!File.Exists(ftdiExePath))
            {
                Log("Erreur : FTDI_driver_c.exe introuvable.");
                throw new FileNotFoundException("FTDI_driver_c.exe introuvable.");
            }

            ftdiProcess = Process.Start(new ProcessStartInfo
            {
                FileName = ftdiExePath,
                UseShellExecute = false,
                RedirectStandardOutput = false,
                CreateNoWindow = false
            });
            Log("Driver FTDI démarré.");

            
            Thread.Sleep(1000);

            // Vérifier si le FTDI écoute sur 5000
            using (var testClient = new TcpClient())
            {
                testClient.Connect("localhost", 5000);
                Log("Connexion au FTDI réussie, FTDI est prêt.");
            }
        }
        catch (Exception ex)
        {
            Log($"Erreur lors du démarrage du FTDI : {ex.Message}");
            throw;
        }*/
        listener.Start();

        Log("Serveur demarre, en attente de connexions sur le port 49900...");

        while (isRunning)
        {
            try
            {
                TcpClient client = listener.AcceptTcpClient();
                ClientInfo clientInfo = new ClientInfo(client, clientIdCounter++);
                lock (clients)
                {
                    clients.Add(clientInfo);
                }

                string clientAddress = ((IPEndPoint)client.Client.RemoteEndPoint).ToString();
                Log($"Client {clientInfo.Id} est connecte depuis {clientAddress}");

                Thread clientThread = new Thread(() => HandleClient(clientInfo));
                clientThread.Start();
            }
            catch (Exception ex)
            {
                if (isRunning)
                {
                    Log($"Erreur lors de acceptation d un client : {ex.Message}");
                }
            }
        }
    }

    private string readMessage(StreamReader reader, String clientName)
    {
        string command =  "";
        try
        {
            command = reader.ReadLine(); 
            Log($"Commande reçue de Client {clientName} : {command}");
        }
        catch (Exception ex)
        {
            command =  "";
            Log($"Client {clientName} erreur lors de la lecture du message : {ex.Message}");
        }
        return command;
    }

    private bool writeMessage(string message, StreamWriter writer, String clientName, int nbRetry = 5)
    {
        for (int i = 0; i < nbRetry; i++)
        {
            try
            {
                Log($"Commande envoyée au Client {clientName} : {message}");
                writer.WriteLine(message);
                writer.Flush();
                return true;
            }
            catch (Exception ex)
            {
                Log($"Client {clientName} erreur lors de la tentative {i} de l'écriture du message : {ex.Message}");
            }
        }
        Log($"Client {clientName} erreur lors de l'écriture du message : {message}");
        return false;
    }
    private void sendMessage(string message, StreamReader reader, StreamWriter writer, String clientName, bool useAck, int nbRetry = 5)
    {
        if (useAck)
        {
            bool sendSuccess = false;
            int sendSize = Encoding.UTF8.GetByteCount(message);
            message += sendKeyword + sendSize.ToString();

            for (int i = 0; i < nbRetry; i++)
            {
                writeMessage(message, writer, clientName);

                string command =  readMessage(reader, clientName);
                int index = command.IndexOf(receivedKeyword);
                if (index != -1)
                {
                    int startIndex = index + receivedKeyword.Length;
                    string sizeValue = command.Substring(index + receivedKeyword.Length, command.Length-startIndex);
                    int receivedSize = 0;
                    if (Int32.TryParse(sizeValue, out receivedSize))
                    {
                        if(receivedSize == sendSize)
                        {
                            sendSuccess = true;
                            break;
                        }
                        else {
                            Log($"Client {clientName}, mauvaise taille du message reçu, attendu {sendSize}, réél {receivedSize}, message {command}.");
                        }
                    }
                    else {
                        Log($"Client {clientName}, pas de taille dans le message reçu : message {command}.");
                    }
                }
                else {
                    Log($"Client {clientName}, pas de mot clé {receivedKeyword} dans le message reçu : message {command}.");
                }
            }
            if(!sendSuccess)
            {
                Log($"Client {clientName}, erreur lors de l'envoi du message {message}, même après plusieurs tenatives.");
            }
        }
        else 
        {
            writeMessage(message, writer, clientName);
        }
    }

    private string receiveMessage(StreamReader reader, StreamWriter writer, String clientName, out bool useAck)
    {
        string command = "";
        useAck = false;
        bool receiveSuccess = false;
        for (int i = 0; i < 5; i++)
        {
            command = readMessage(reader, clientName);

            int index = command.IndexOf(sendKeyword);
            if (index != -1)
            {
                int startIndex = index + sendKeyword.Length;
                string sizeValue = command.Substring(startIndex, command.Length-startIndex);
                int expectedSize = 0;
                if (Int32.TryParse(sizeValue, out expectedSize))
                {
                    int actualSize = Encoding.UTF8.GetByteCount(command.Substring(0, index));
                    writeMessage(receivedKeyword + actualSize.ToString(), writer, clientName);
                    if (actualSize == expectedSize)
                    {
                        command = command.Substring(0, index);
                        receiveSuccess = true;
                        useAck = true;
                        break;
                    }
                }
            }
            else {
                receiveSuccess = true;
                useAck = false;
                break;
            }
        }
        if(!receiveSuccess)
        {
            Log($"Client {clientName}, erreur lors de la reception du message, même après plusieurs tenatives.");
        }
        return command;
    }
    private void HandleClient(ClientInfo clientInfo)
    {
        TcpClient client = clientInfo.client;
        StreamReader reader = clientInfo.reader;
        StreamWriter writer = clientInfo.writer;
        string clientAddress = "";
        string clientName = $"{clientInfo.Id}_{clientAddress}";

        try
        {

            while (client.Connected && isRunning)
            {
                bool ackUsed = false;
                string command = receiveMessage(reader, writer, clientName , out ackUsed);
                if (string.IsNullOrEmpty(command))
                {
                    Thread.Sleep(250);
                    continue;
                }

                if (command.ToLower() == "exit")
                {
                    sendMessage("Deconnexion en cours...", reader, writer, clientName, ackUsed);
                    break;
                }
                else if (command.ToLower() == "shutdown")
                {
                    sendMessage("Arret du serveur...", reader, writer, clientName, ackUsed);
                    Stop();
                    return;
                }

                string response = ProcessCommand(command);
                sendMessage(response, reader, writer, clientName, ackUsed);
            }
        }
        catch (IOException ex)
        {
            Log($"Client {clientInfo.Id} ({clientAddress}) deconnecte brutalement : {ex.Message}");
        }
        catch (Exception ex)
        {
            Log($"Erreur avec Client {clientInfo.Id} ({clientAddress}) : {ex.Message}");
        }
        finally
        {
            lock (clients)
            {
                clients.Remove(clientInfo);
            }
            writer.Close();
            reader.Close();
            client.Close();
            Log($"Client {clientName} est deconnecte.");
        }
    }

     private string ProcessCommand(string command)
    {
        // Vérifier si la commande (commence par "relai")-->direction FTDI
        if (command.ToLower().StartsWith("relai"))
        {
            try
            {
                using (var ftdiClient = new TcpClient("localhost", 5000))
                {
                    NetworkStream stream = ftdiClient.GetStream();
                    StreamWriter writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true };
                    StreamReader reader = new StreamReader(stream, Encoding.ASCII);

                    // Envoyer  au FTDI
                    writer.WriteLine(command);
                    Log($"Commande envoyé au FTDI : {command}");

                    // Lire la reponse du FTDI
                    string response = reader.ReadLine();
                    Log($"Reponse recu du FTDI : {response}");
                    return response ?? "KO:\"Rps vide du FTDI\"";
                }
            }
            catch (Exception ex)
            {
                Log($"Erreur lors de la communication avec le FTDI : {ex.Message}");
                return $"KO:\"Erreur FTDI : {ex.Message}\"";
            }
        }

        string[] parts = command.Split(' ');
        string cmd = parts[0].ToLower();
        string deviceName = parts.Length > 1 ? parts[1] : null;
        string parameter = parts.Length > 2 ? parts[2] : null;

        if (cmd == "list")
        {
            lock (clients)
            {
                if (clients.Count == 0)
                    return "Aucun client connecté.";
                string clientList = "Clients connectés :\n";
                foreach (var client in clients)
                {
                    string addr = ((IPEndPoint)client.client.Client.RemoteEndPoint).ToString();
                    clientList += $"Client {client.Id} ({addr})\n";
                }
                return clientList.TrimEnd('\n');
            }
        }

        if (cmd == "initialise")
        {
            return InitializeInstruments();
        }

        if (mtgTokens == null || !mtgTokens.ContainsKey(cmd))
            return "Commande inconnue";

        if (instruments.Count == 0)
            return "Équipements non initialisés. Utilisez la commande 'Initialise'.";

        if (deviceName == null)
            return "Erreur : appareil non spécifié";

        var device = testbenchConfig?.Find(d => d["name"] == deviceName);
        if (device == null)
            return "Équipement inconnu";

        if (!instruments.ContainsKey(deviceName))
            return "Instrument non connecté";

        string deviceType = device["type"];
        if (equipmentCommands == null || !equipmentCommands.ContainsKey(deviceType) || !equipmentCommands[deviceType].ContainsKey(cmd))
            return "Commande non supportée par cet équipement";

        string scpiCommand = equipmentCommands[deviceType][cmd];
        if (parameter != null && scpiCommand.Contains("{value}"))
            scpiCommand = scpiCommand.Replace("{value}", parameter);

        try
        {
            return instruments[deviceName].SendCommand(scpiCommand);
        }
        catch (Exception ex)
        {
            return $"Erreur : {ex.Message}";
        }
    }

    public void Stop()
    {
        isRunning = false;
        listener.Stop();
        lock (clients)
        {
            foreach (ClientInfo clientInfo in clients)
            {
                clientInfo.writer.WriteLine("Serveur arrête.");
                clientInfo.writer.Flush();
                clientInfo.client.Close();
                clientInfo.writer.Close();
                clientInfo.reader.Close();
            }
            clients.Clear();
        }

        // Arreter le processus FTDI 
        if (ftdiProcess != null && !ftdiProcess.HasExited) // check si il est deja lancé!
        {
            ftdiProcess.Kill();
            ftdiProcess = null;
            Log("Driver FTDI arrêté.");
        }

        Log("Serveur arrête.");
    }

    private void Log(string message)
    {
        string logMessage = $"[{DateTime.Now}] {message}";
        Console.WriteLine(logMessage);
        try
        {
            lock (clients)
            {
                File.AppendAllText(logFilePath, logMessage + "\n");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Erreur d ecriture dans le log : {ex.Message}");
        }
    }
}

public class ClientInfo
{
    public TcpClient client;
    public StreamWriter writer;
    public StreamReader reader;
    public int Id { get; }

    public ClientInfo(TcpClient client, int id)
    {
        this.client = client;
        this.Id = id;
        NetworkStream stream = client.GetStream();
        writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
        reader = new StreamReader(stream, Encoding.UTF8);
    }
}