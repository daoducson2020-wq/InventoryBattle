using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI; 

public class MapView : MonoBehaviour
{
    public static MapView Instance { get; private set; }

    [Header("Scene Names (Scene Name in Build Settings)")]
    [SerializeField] private string mapSceneName = "MapScene";
    [SerializeField] private string battleSceneName = "BattleScene";
    [SerializeField] private string shopSceneName = "ShopScene";
    [SerializeField] private string campfireSceneName = "CampfireScene";
    [SerializeField] private string treasureSceneName = "TreasureScene";
    [SerializeField] private string miniBossSceneName = "MiniBossScene";
    [SerializeField] private string bossSceneName = "BossScene";

    [Header("Dependencies")]
    [SerializeField] private MapGenerator mapGenerator;
    [SerializeField] private Camera mapCamera;

    [Header("Containers (Empty GameObjects)")]
    [SerializeField] private Transform visualsContainer;
    [SerializeField] private Transform roomsContainer;
    [SerializeField] private Transform linesContainer;

    [Header("Prefabs")]
    [SerializeField] private MapRoom mapRoomPrefab;
    [SerializeField] private LineRenderer mapLinePrefab;

    [Header("Other Settings")]
    [SerializeField] private float scrollStep = 2f;
    [SerializeField] private float maxScrollPerFrame = 4f;
    [SerializeField] private float maxScrollLead = 6f;
    [SerializeField] private float scrollSmoothTime = 0.08f;

    private List<List<Room>> mapData = new List<List<Room>>();
    private List<MapRoom> spawnedRooms = new List<MapRoom>();

    public List<List<Room>> MapData => mapData;
    public int FloorsClimbed { get; private set; } = 0;
    public Room LastRoom { get; private set; } = null;

    private float minCameraY = 0f;
    private float maxCameraY = 0f;
    private float savedCameraY = 0f; // Lưu vị trí cuộn Camera trước khi chuyển Scene
    private Vector3 camPos;
    private Vector3 camVelocity;
    private bool isAutoFocusing = false;

    private void Awake()
    {
        // 2. Giữ MapSystem không bị hủy khi chuyển sang Scene chiến đấu
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);

        maxCameraY = MapGenerator.Y_DIST * MapGenerator.FLOORS;
    }

    private void OnEnable()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDisable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    // Map loaded from the save file, waiting for MapView to apply it (works even if MapScene has no SaveLoadUI)
    private static List<List<Room>> pendingMap;
    private static int pendingFloor;

    public static void SetPendingMap(List<List<Room>> map, int floor)
    {
        pendingMap = map;
        pendingFloor = floor;
    }

    private bool TryApplyPendingMap()
    {
        if (pendingMap == null || pendingMap.Count == 0) return false;
        List<List<Room>> map = pendingMap;
        int floor = pendingFloor;
        pendingMap = null;
        LoadMap(map, floor);
        if (GameSession.Instance != null)
        {
            GameSession.Instance.SaveMapData(map, floor);
            // Consumed: otherwise every return to MapScene would reload this stale snapshot
            GameSession.Instance.ClearPendingMapLoad();
        }
        return true;
    }

    private void Start()
    {
        if (TryApplyPendingMap()) return;

        if (GameSession.Instance != null && GameSession.Instance.HasSavedMap)
        {
            LoadMap(GameSession.Instance.SavedMapData, GameSession.Instance.CurrentFloor);
            GameSession.Instance.ClearPendingMapLoad();
            return;
        }

        // Chỉ sinh bản đồ mới hoàn toàn ở lần đầu tiên vào game
        if (mapData.Count == 0)
        {
            GenerateNewMap();
            UnlockFloor(0);
        }

        JumpToAvailableNode();
    }

    // 3. Tự động xử lý khi chuyển qua lại giữa MapScene và các Scene màn chơi
    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name == mapSceneName)
        {
            mapCamera = Camera.main;

            if (TryApplyPendingMap())
            {
                // saved map applied
            }
            else if (GameSession.Instance != null && GameSession.Instance.HasSavedMap)
            {
                LoadMap(GameSession.Instance.SavedMapData, GameSession.Instance.CurrentFloor);
                GameSession.Instance.ClearPendingMapLoad();
            }
            else if (mapData.Count == 0)
            {
                GenerateNewMap();
                UnlockFloor(0);
            }

            // Hiện lại bản đồ và mở khóa các Node nối tiếp từ phòng vừa hoàn thành
            visualsContainer.gameObject.SetActive(true);
            if (LastRoom != null)
            {
                UnlockNextRooms();
            }
            else if (FloorsClimbed == 0)
            {
                UnlockFloor(0);
            }

            // Tự động nhảy Camera đưa Node có thể chọn hiện tại vào giữa màn hình
            JumpToAvailableNode();
            AutoSave();
        }
        else
        {
            // Khi đang ở trong BattleScene / ShopScene: Ẩn hình ảnh bản đồ đi
            visualsContainer.gameObject.SetActive(false);
        }
    }

    private void AutoSave()
    {
        if (mapData == null || mapData.Count == 0) return;

        GameSession session = GameSession.Instance;
        SaveData data = new SaveData
        {
            playerID = GameSession.Instance != null ? GameSession.Instance.PlayerID : System.Guid.NewGuid().ToString(),
            playerName = GameSession.Instance != null ? GameSession.Instance.PlayerName : "Hero",
            lastUpdate = System.DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            floor = FloorsClimbed,
            wallet = session != null ? session.CurrentGold : 0,
            currentHealth = session != null ? session.CurrentHealth : 0,
            maxHealth = session != null && session.HasSavedHealth ? session.CurrentMaxHealth : 0,
            inventoryDatas = session != null
                ? new List<InventorySaveData>(session.PlayerInventoryDatas)
                : new List<InventorySaveData>(),
            mapData = ConvertToSaveMapData(mapData)
        };
        SaveSystem.WriteSave(data);
    }

    private void Update()
    {
        if (visualsContainer.gameObject.activeInHierarchy)
        {
            HandleCameraScroll();
        }
    }

    private void HandleCameraScroll()
    {
        if (mapCamera == null || Time.timeScale == 0f) return;

        float currentCamY = mapCamera.transform.position.y;
        float scrollDelta = Input.mouseScrollDelta.y;
        if (Mathf.Abs(scrollDelta) > 0.001f)
        {
            if (isAutoFocusing)
            {
                camPos.y = currentCamY;
                camVelocity = Vector3.zero;
                isAutoFocusing = false;
            }

            float step = Mathf.Clamp(scrollDelta * scrollStep, -maxScrollPerFrame, maxScrollPerFrame);

            // Đổi chiều cuộn thì dừng quán tính cũ ngay lập tức
            if ((camPos.y - currentCamY) * step < 0f)
            {
                camPos.y = currentCamY;
                camVelocity = Vector3.zero;
            }

            float minTargetY = Mathf.Max(minCameraY, currentCamY - maxScrollLead);
            float maxTargetY = Mathf.Min(maxCameraY, currentCamY + maxScrollLead);
            camPos.y = Mathf.Clamp(camPos.y + step, minTargetY, maxTargetY);
            camPos.y = Mathf.Clamp(camPos.y, minCameraY, maxCameraY);
        }
        else if (isAutoFocusing && Mathf.Abs(currentCamY - camPos.y) < 0.05f)
        {
            isAutoFocusing = false;
        }

        float smoothTime = isAutoFocusing ? Mathf.Max(scrollSmoothTime, 0.15f) : scrollSmoothTime;
        Vector3 newPos = new(mapCamera.transform.position.x, camPos.y, mapCamera.transform.position.z);
        mapCamera.transform.position = Vector3.SmoothDamp(
            mapCamera.transform.position,
            newPos,
            ref camVelocity,
            smoothTime,
            Mathf.Infinity,
            Time.unscaledDeltaTime
        );
        savedCameraY = camPos.y;
    }

    private bool TryGetAvailableNodeCenterY(out float targetY)
    {
        float sumY = 0f;
        int count = 0;

        foreach (MapRoom mapRoom in spawnedRooms)
        {
            if (mapRoom != null && mapRoom.Available)
            {
                sumY += mapRoom.transform.position.y;
                count++;
            }
        }

        if (count > 0)
        {
            targetY = sumY / count;
            return true;
        }

        if (LastRoom != null)
        {
            float baseY = roomsContainer != null ? roomsContainer.position.y : 0f;
            targetY = baseY + LastRoom.position.y;
            return true;
        }

        targetY = minCameraY;
        return false;
    }

    // Nhảy ngay lập tức đưa các Node hiện tại có thể chọn vào chính giữa màn hình
    [ContextMenu("Jump To Available Node")]
    public void JumpToAvailableNode()
    {
        if (Instance != null && Instance != this)
        {
            Instance.JumpToAvailableNode();
            return;
        }

        TryGetAvailableNodeCenterY(out float targetY);
        targetY = Mathf.Clamp(targetY, minCameraY, maxCameraY);

        savedCameraY = targetY;
        camPos.y = targetY;
        camVelocity = Vector3.zero;
        isAutoFocusing = false;

        if (mapCamera == null)
        {
            mapCamera = Camera.main;
        }

        if (mapCamera != null)
        {
            Vector3 currentCamPos = mapCamera.transform.position;
            currentCamPos.y = targetY;
            mapCamera.transform.position = currentCamPos;
            camPos = currentCamPos;
        }
    }

    // Cuộn mượt tự động đưa các Node hiện tại có thể chọn vào chính giữa màn hình (gắn vào Button UI nếu cần)
    [ContextMenu("Smooth Focus Available Node")]
    public void SmoothFocusAvailableNode()
    {
        if (Instance != null && Instance != this)
        {
            Instance.SmoothFocusAvailableNode();
            return;
        }

        TryGetAvailableNodeCenterY(out float targetY);
        targetY = Mathf.Clamp(targetY, minCameraY, maxCameraY);

        savedCameraY = targetY;
        camPos.y = targetY;
        camVelocity = Vector3.zero;
        isAutoFocusing = true;
    }

    // --- KHI NGƯỜI CHƠI CLICK CHỌN 1 NODE ---
    private void OnMapRoomSelected(Room room)
    {
        // Khóa toàn bộ các Node cùng tầng
        foreach (MapRoom mapRoom in spawnedRooms)
        {
            if (mapRoom.RoomData.row == room.row)
            {
                mapRoom.Available = false;
            }
        }

        LastRoom = room;
        FloorsClimbed++;
        if (GameSession.Instance != null)
        {
            GameSession.Instance.SetCurrentFloor(FloorsClimbed);
        }

        // Lưu lại độ cao Camera đang cuộn trước khi rời Scene
        savedCameraY = camPos.y;

        // Chuyển sang Scene tương ứng với loại Node vừa chọn
        SoundManager.Instance.PlayButtonPressed();
        LoadSceneForRoom(room.type);
    }

    private void LoadSceneForRoom(RoomType type)
    {
        switch (type)
        {
            case RoomType.Monster:
                StartCoroutine(PlayMusic());
                SceneManager.LoadScene(battleSceneName);
                break;
            case RoomType.Shop:
                MusicManager.Instance.PlayShopMusic();
                SceneManager.LoadScene(shopSceneName);
                break;
            case RoomType.Campfire:
                MusicManager.Instance.PlayCampFireMusic();
                SceneManager.LoadScene(campfireSceneName);
                break;
            case RoomType.Treasure:
                MusicManager.Instance.PlayTreasureMusic();
                SceneManager.LoadScene(treasureSceneName);
                break;
            case RoomType.MiniBoss:
                StartCoroutine(PlayMusic());
                SceneManager.LoadScene(miniBossSceneName);
                break;
            case RoomType.Boss:
                MusicManager.Instance.PlayBossMusic();
                SceneManager.LoadScene(bossSceneName);
                break;
        }
    }

    IEnumerator PlayMusic()
    {
        MusicManager.Instance.StopPlayMusic();
        yield return new WaitForSeconds(1.9f);
        MusicManager.Instance.PlayBattleMusic();
    }

    // --- 1. KHỞI TẠO VÀ VẼ BẢN ĐỒ ---
    public void GenerateNewMap()
    {
        FloorsClimbed = 0;
        LastRoom = null;
        savedCameraY = 0f;
        camPos.y = 0f;
        camVelocity = Vector3.zero;

        mapData = mapGenerator.GenerateMap();
        CreateMapVisuals();
    }

    public void ResetMap()
    {
        FloorsClimbed = 0;
        LastRoom = null;
        savedCameraY = 0f;
        camPos.y = 0f;
        camVelocity = Vector3.zero;
        pendingMap = null;
        pendingFloor = 0;
        mapData.Clear();
        ClearExistingVisuals();
    }

    public void LoadMap(List<List<Room>> loadedMapData, int loadedFloor)
    {
        if (loadedMapData == null || loadedMapData.Count == 0)
        {
            GenerateNewMap();
            UnlockFloor(0);
            JumpToAvailableNode();
            return;
        }

        mapData = loadedMapData;
        FloorsClimbed = Mathf.Max(0, loadedFloor);
        LastRoom = null;

        foreach (List<Room> floorRooms in mapData)
        {
            foreach (Room room in floorRooms)
            {
                if (room.selected && room.row < FloorsClimbed)
                {
                    if (LastRoom == null || room.row >= LastRoom.row)
                    {
                        LastRoom = room;
                    }
                }
            }
        }

        CreateMapVisuals();

        if (FloorsClimbed == 0 || LastRoom == null)
        {
            UnlockFloor(0);
        }
        else
        {
            UnlockNextRooms();
        }

        JumpToAvailableNode();
    }

    public static List<MapFloorSaveData> ConvertToSaveMapData(List<List<Room>> sourceMap)
    {
        List<MapFloorSaveData> result = new List<MapFloorSaveData>();
        if (sourceMap == null) return result;

        foreach (List<Room> floor in sourceMap)
        {
            MapFloorSaveData floorSave = new MapFloorSaveData();
            foreach (Room room in floor)
            {
                room.nextRoomColumns.Clear();
                if (room.nextRooms != null)
                {
                    foreach (Room next in room.nextRooms)
                    {
                        room.nextRoomColumns.Add(next.column);
                    }
                }
                floorSave.rooms.Add(room);
            }
            result.Add(floorSave);
        }

        return result;
    }

    public static List<List<Room>> ConvertFromSaveMapData(List<MapFloorSaveData> savedFloors)
    {
        List<List<Room>> result = new List<List<Room>>();
        if (savedFloors == null) return result;

        foreach (MapFloorSaveData floorSave in savedFloors)
        {
            result.Add(new List<Room>(floorSave.rooms));
        }

        for (int i = 0; i < result.Count; i++)
        {
            foreach (Room room in result[i])
            {
                room.nextRooms = new List<Room>();
                if (room.nextRoomColumns == null || i + 1 >= result.Count) continue;

                foreach (int col in room.nextRoomColumns)
                {
                    if (col >= 0 && col < result[i + 1].Count)
                    {
                        room.nextRooms.Add(result[i + 1][col]);
                    }
                }
            }
        }

        return result;
    }

    private void CreateMapVisuals()
    {
        ClearExistingVisuals();

        // Duyệt qua toàn bộ lưới và chỉ sinh những phòng có đường nối (nextRooms.Count > 0)
        foreach (List<Room> floor in mapData)
        {
            foreach (Room room in floor)
            {
                if (room.nextRooms.Count > 0)
                {
                    SpawnRoom(room);
                }
            }
        }

        // Phòng Boss ở tầng cuối cùng không có nextRooms nên phải được gọi sinh riêng
        int middle = Mathf.FloorToInt(MapGenerator.MAP_WIDTH * 0.5f);
        Room bossRoom = mapData[MapGenerator.FLOORS - 1][middle];
        SpawnRoom(bossRoom);

        // Căn giữa toàn bộ cụm Visuals theo chiều ngang (X = 0)
        float mapWidthPixels = (MapGenerator.MAP_WIDTH - 1) * MapGenerator.X_DIST;
        if (visualsContainer != null)
        {
            visualsContainer.localPosition = new Vector3(-mapWidthPixels * 0.5f, 0f, 0f);
        }
    }

    private void SpawnRoom(Room room)
    {
        MapRoom newMapRoom = Instantiate(mapRoomPrefab, roomsContainer);
        newMapRoom.Setup(room);
        newMapRoom.OnSelected += OnMapRoomSelected;
        spawnedRooms.Add(newMapRoom);

        // Vẽ các đường nối từ phòng này lên tầng tiếp theo
        ConnectLines(room);

        // Hiển thị lại vòng tròn đánh dấu nếu tải lại từ file Save
        if (room.selected && room.row < FloorsClimbed)
        {
            newMapRoom.ShowSelected();
        }
    }

    private void ConnectLines(Room room)
    {
        if (room.nextRooms.Count == 0) return;

        foreach (Room next in room.nextRooms)
        {
            LineRenderer newLine = Instantiate(mapLinePrefab, linesContainer);
            // Quan trọng: Tắt Use World Space trên LineRenderer để tọa độ đi theo Container
            newLine.useWorldSpace = false;
            newLine.positionCount = 2;
            newLine.SetPosition(0, room.position);
            newLine.SetPosition(1, next.position);
        }
    }

    private void ClearExistingVisuals()
    {
        foreach (MapRoom mr in spawnedRooms)
        {
            if (mr != null)
            {
                mr.OnSelected -= OnMapRoomSelected;
                Destroy(mr.gameObject);
            }
        }
        spawnedRooms.Clear();

        foreach (Transform child in linesContainer)
        {
            Destroy(child.gameObject);
        }
    }

    // --- 2. LOGIC MỞ KHÓA VÀ CHỌN ĐƯỜNG ĐI ---
    public void UnlockFloor(int whichFloor = 0)
    {
        foreach (MapRoom mapRoom in spawnedRooms)
        {
            if (mapRoom.RoomData.row == whichFloor)
            {
                mapRoom.Available = true;
            }
        }
    }

    // Gọi hàm này sau khi người chơi thắng trận đấu / rời khỏi Shop và quay lại bản đồ
    public void UnlockNextRooms()
    {
        if (LastRoom == null) return;

        foreach (MapRoom mapRoom in spawnedRooms)
        {
            if (LastRoom.nextRooms.Contains(mapRoom.RoomData))
            {
                mapRoom.Available = true;
            }
        }
    }
}