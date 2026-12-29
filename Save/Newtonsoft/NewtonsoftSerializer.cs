using System.Globalization;
using System.IO;
using System.Text;

using Newtonsoft.Json;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// Newtonsoft.Json 을 쓰는 직렬화기입니다. JsonUtilitySerializer 가 다루지 못하는 Dictionary, DateTime, null 이 필요할 때 씁니다.
    /// </summary>
    /// <remarks>
    /// 기본 설정은 UnitySerializationContractResolver 로 Unity 직렬화 규칙을 따릅니다.
    /// 다형성이 필요하면 TypeNameHandling 을 켠 설정을 넘기되, 저장 데이터에 적힌 타입을 그대로 만들게 되므로 신뢰할 수 있는 데이터에만 씁니다.
    /// 이 어셈블리는 com.unity.nuget.newtonsoft-json 패키지가 있어 COCOALIB_NEWTONSOFT 가 정의됐을 때만 컴파일됩니다.
    /// <para>
    /// JsonConvert 처럼 호출마다 설정에서 JsonSerializer 를 새로 만들지 않고, 처음 쓸 때 한 번 만들어 재사용합니다.
    /// 그래서 그 뒤에 넘긴 설정 객체나 JsonConvert.DefaultSettings 를 바꿔도 반영되지 않습니다. 설정을 바꾸려면 새 인스턴스를 만드세요.
    /// </para>
    /// </remarks>
    public sealed class NewtonsoftSerializer : ISaveSerializer
    {
        #region Fields

        private readonly JsonSerializerSettings _settings;

        //== 계약 캐시는 resolver 에 있지만, JsonSerializer 를 설정에서 만드는 데도 설정 복사와 할당이 들어 한 번만 만듭니다.
        //== 설정을 바꾸지 않는 한 여러 스레드에서 함께 써도 됩니다. 처음 쓸 때 만들어 JsonConvert.DefaultSettings 를 앱 시작 때 정한 경우도 따릅니다.
        private JsonSerializer _serializer;

        #endregion

        #region Constructors

        /// <param name="settings">
        /// 직렬화 설정. null 이면 CreateDefaultSettings 를 씁니다.
        /// ContractResolver 가 비어 있으면 넘긴 객체에 UnitySerializationContractResolver 를 채워 넣습니다.
        /// </param>
        public NewtonsoftSerializer(JsonSerializerSettings settings = null)
        {
            _settings = PrepareSettings(settings);
        }

        #endregion

        #region Public API

        /// <summary>
        /// 기본 설정을 만듭니다. PooledJsonSerializer 도 이 설정을 써서 두 직렬화기의 결과가 같습니다.
        /// </summary>
        public static JsonSerializerSettings CreateDefaultSettings()
        {
            return new JsonSerializerSettings
            {
                Formatting = Formatting.None,
                NullValueHandling = NullValueHandling.Include,
                ContractResolver = UnitySerializationContractResolver.Instance
            };
        }

        public string Serialize<T>(T value)
        {
            JsonSerializer serializer = GetSerializer();

            //== JsonConvert.SerializeObject 와 같은 방식으로 씁니다. 숫자와 날짜가 기기 지역 설정을 따르지 않도록 고정 문화권을 씁니다.
            StringWriter stringWriter = new StringWriter(new StringBuilder(256), CultureInfo.InvariantCulture);
            using (JsonTextWriter jsonWriter = new JsonTextWriter(stringWriter))
            {
                jsonWriter.Formatting = serializer.Formatting;
                serializer.Serialize(jsonWriter, value, typeof(T));
            }

            return stringWriter.ToString();
        }

        public T Deserialize<T>(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return default;
            }

            using (JsonTextReader jsonReader = new JsonTextReader(new StringReader(raw)))
            {
                return (T)GetSerializer().Deserialize(jsonReader, typeof(T));
            }
        }

        #endregion

        #region Private Helpers

        private JsonSerializer GetSerializer()
        {
            JsonSerializer serializer = _serializer;
            if (serializer != null)
            {
                return serializer;
            }

            //== 두 스레드가 동시에 만들어도 같은 설정의 객체라 어느 쪽을 써도 됩니다.
            serializer = CreateSerializer(_settings);
            _serializer = serializer;
            return serializer;
        }

        #endregion

        #region Internal API

        //== null 이면 기본 설정을 만들고, resolver 가 비어 있으면 채웁니다. PooledJsonSerializer 와 같은 규칙을 씁니다.
        //== resolver 를 비워 두면 Newtonsoft 기본 규칙으로 돌아가 Uni 컨테이너와 Unity 구조체가 다르게 기록됩니다.
        internal static JsonSerializerSettings PrepareSettings(JsonSerializerSettings settings)
        {
            if (settings == null)
            {
                return CreateDefaultSettings();
            }

            if (settings.ContractResolver == null)
            {
                settings.ContractResolver = UnitySerializationContractResolver.Instance;
            }

            return settings;
        }

        //== JsonConvert 와 같게 JsonConvert.DefaultSettings 를 바탕에 깔고 넘긴 설정을 덮어 만듭니다.
        //== JsonConvert.DeserializeObject 는 설정에서 따로 정하지 않았으면 CheckAdditionalContent 를 켜 뒤에 남은 내용이 있을 때 실패하게 하므로 같게 맞춥니다.
        //== 설정의 CheckAdditionalContent 는 null 이 될 수 없는 bool 이라 '정하지 않음'과 '끔'을 밖에서 가릴 수 없습니다(JsonConvert 는 내부 API 로 가립니다).
        //== 그래서 설정에서 켠 경우와 정하지 않은 경우 모두 켜지고, 일부러 false 로 끈 설정만 JsonConvert 와 달리 켜집니다. 직렬화에는 영향이 없습니다.
        internal static JsonSerializer CreateSerializer(JsonSerializerSettings settings)
        {
            JsonSerializer serializer = JsonSerializer.CreateDefault(settings);
            serializer.CheckAdditionalContent = true;
            return serializer;
        }

        #endregion
    }
}
