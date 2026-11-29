using UnityEngine;

namespace ShadowShift
{
    [DisallowMultipleComponent]
    public sealed class GameAudioManager : MonoBehaviour
    {
        private const float HoverCooldown = 0.03f;

        [Header("Background Music")]
        [SerializeField] private AudioClip bgmClip;
        [SerializeField, Range(0f, 1f)] private float bgmVolume = 0.45f;
        [SerializeField, Min(0.05f)] private float bgmFadeOutDuration = 3f;
        [SerializeField, Min(0.05f)] private float bgmFadeInDuration = 1f;

        [Header("UI Sound Effects")]
        [SerializeField] private AudioClip buttonHoverClip;
        [SerializeField, Range(0f, 1f)] private float buttonHoverVolume = 0.7f;
        [SerializeField] private AudioClip buttonClickClip;
        [SerializeField, Range(0f, 1f)] private float buttonClickVolume = 0.8f;

        [Header("Transition Sound Effects")]
        [SerializeField] private AudioClip lampSwitchClip;
        [SerializeField, Range(0f, 1f)] private float lampSwitchVolume = 0.45f;

        private AudioSource bgmSource;
        private AudioSource uiSource;
        private AudioSource sfxSource;
        private float lastHoverTime = -1f;

        public static GameAudioManager Instance { get; private set; }

        public static void PlayButtonHover()
        {
            if (Instance != null)
                Instance.PlayHoverInternal();
        }

        public static void PlayButtonClick()
        {
            if (Instance != null)
                Instance.PlayClickInternal();
        }

        public static void PlayLampSwitch(float pitch = 1f, float volumeScale = 1f)
        {
            if (Instance != null)
                Instance.PlayLampSwitchInternal(pitch, volumeScale);
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            bgmSource = CreateAudioSource("BGM Source");
            uiSource = CreateAudioSource("UI Audio Source");
            sfxSource = CreateAudioSource("Lamp Switch Source");

            if (bgmClip != null)
            {
                bgmSource.clip = bgmClip;
                bgmSource.volume = 0f;
                bgmSource.Play();
            }
        }

        private void Update()
        {
            if (bgmClip == null || bgmSource == null)
                return;

            if (!bgmSource.isPlaying)
            {
                bgmSource.time = 0f;
                bgmSource.volume = 0f;
                bgmSource.Play();
                return;
            }

            float length = bgmClip.length;
            if (length <= 0f)
                return;

            float time = bgmSource.time;
            float remaining = length - time;
            if (remaining <= 0.05f)
            {
                bgmSource.Stop();
                bgmSource.time = 0f;
                bgmSource.volume = 0f;
                bgmSource.Play();
            }
            else if (remaining < bgmFadeOutDuration)
            {
                bgmSource.volume = bgmVolume * Mathf.Clamp01(remaining / bgmFadeOutDuration);
            }
            else if (time < bgmFadeInDuration)
            {
                bgmSource.volume = bgmVolume * Mathf.Clamp01(time / bgmFadeInDuration);
            }
            else
            {
                bgmSource.volume = bgmVolume;
            }
        }

        private AudioSource CreateAudioSource(string childName)
        {
            var child = new GameObject(childName);
            child.transform.SetParent(transform, false);
            var source = child.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = false;
            source.spatialBlend = 0f;
            source.ignoreListenerPause = true;
            return source;
        }

        private void PlayHoverInternal()
        {
            if (buttonHoverClip == null || uiSource == null)
                return;

            float now = Time.unscaledTime;
            if (lastHoverTime >= 0f && now - lastHoverTime < HoverCooldown)
                return;

            lastHoverTime = now;
            uiSource.PlayOneShot(buttonHoverClip, buttonHoverVolume);
        }

        private void PlayClickInternal()
        {
            if (buttonClickClip == null || uiSource == null)
                return;

            uiSource.PlayOneShot(buttonClickClip, buttonClickVolume);
        }

        private void PlayLampSwitchInternal(float pitch, float volumeScale)
        {
            if (lampSwitchClip == null || sfxSource == null)
                return;

            sfxSource.pitch = pitch;
            sfxSource.PlayOneShot(lampSwitchClip, lampSwitchVolume * Mathf.Clamp01(volumeScale));
        }
    }
}
