using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public class CampfireHeal : MonoBehaviour
{
    [SerializeField] private Health playerHealth;
    [SerializeField] private Animator animator1;
    [SerializeField] private Animator animator2;
    [SerializeField] private Button healButton;
    [SerializeField] private float clickDelay = 2f;

    private bool hasHealed = false;
    private bool canClick = false;

    public void Awake()
    {
        gameObject.SetActive(true);
    }

    private void OnEnable()
    {
        hasHealed = false;
        canClick = false;
        if (healButton != null)
        {
            healButton.interactable = false;
        }
        StartCoroutine(EnableClickAfterDelay());
    }

    private IEnumerator EnableClickAfterDelay()
    {
        yield return new WaitForSeconds(clickDelay);
        canClick = true;
        if (healButton != null && !hasHealed)
        {
            healButton.interactable = true;
        }
    }

    public void HealCampfire()
    {
        if (!canClick || hasHealed || playerHealth == null) return;
        hasHealed = true;

        if (healButton != null)
        {
            healButton.interactable = false;
        }
        if (animator1 != null || animator2 != null)
        {
            animator1.SetTrigger("Heal");
            animator2.SetTrigger("Heal");
            animator1.SetBool("isHealed", true);
            animator2.SetBool("isHealed", true);
        }
        playerHealth.Heal(playerHealth.MaxHealth * 60 / 100);
    }

    public void EndHealAnimation()
    {
        if (animator1 != null)
        {
            animator1.SetBool("isHealed", false);
        }
        gameObject.SetActive(false);
    }
}
